using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;

namespace OsuDaShopee.Core.Generator;

public readonly record struct GenerationProgress(string StageName, float Progress01);

public sealed record BeatmapGenerationResult(
    TempoAnalysisResult Tempo,
    SpectralFeatures Features,
    Dictionary<DifficultyPreset, Beatmap> Beatmaps)
{
    /// <summary>
    /// Full 8-tier Star Rating ladder spanning ~2★ through ~9★ (Easy → Godmode),
    /// calibrated to real musical onsets with zero phantom filler spam.
    /// </summary>
    public List<Beatmap> AllBeatmaps { get; init; } = new();
}

/// <summary>
/// End-to-end offline procedural beatmap generator (DSP v4): STFT/HPSS analysis, variable-BPM detection,
/// prominence-gated musical onset selection, closed-loop 2★–9★ aim/rhythm ladder generation,
/// ergonomic flow placement, HP drain calibration, and star rating calculation.
/// </summary>
public sealed class BeatmapGeneratorPipeline
{
    public const int CurrentGeneratorVersion = 4;

    private readonly SpectralAnalyzer _spectralAnalyzer = new();
    private readonly TempoDetector _tempoDetector = new();
    private readonly OnsetSelector _onsetSelector = new();
    private readonly FlowPlacer _flowPlacer = new();
    private readonly StarRatingCalculator _starRatingCalculator = new();

    private readonly record struct StarTierSpec(
        int TierNumber,
        string Name,
        DifficultyPreset BasePreset,
        double TargetStarRating,
        float Ar,
        float Cs,
        float Od,
        float Hp,
        float Sv,
        OnsetSelectionProfile OnsetProfile,
        PlacementProfile BasePlacement);

    public BeatmapGenerationResult GenerateFromMonoPcm(
        ReadOnlySpan<float> monoSamples,
        int sampleRate,
        int seed,
        Action<GenerationProgress>? onProgress = null,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        onProgress?.Invoke(new GenerationProgress("Analyzing Spectrum", 0f));

        SpectralFeatures features = _spectralAnalyzer.Analyze(
            monoSamples,
            sampleRate,
            p => onProgress?.Invoke(new GenerationProgress("Analyzing Spectrum", 0.40f * p)));

        onProgress?.Invoke(new GenerationProgress("Detecting Tempo", 0.40f));
        TempoAnalysisResult tempo = _tempoDetector.Detect(features);
        onProgress?.Invoke(new GenerationProgress("Detecting Tempo", 0.52f));

        Dictionary<DifficultyPreset, Beatmap> classicBeatmaps = RegenerateInternal(
            features,
            tempo,
            seed,
            onProgress,
            baseProgress: 0.52f,
            spanProgress: 0.14f,
            emitComplete: false,
            focusMode: focusMode);

        List<Beatmap> ladder = GenerateStarLadderInternal(
            features,
            tempo,
            seed,
            onProgress,
            baseProgress: 0.66f,
            spanProgress: 0.34f,
            focusMode: focusMode);

        return new BeatmapGenerationResult(tempo, features, classicBeatmaps)
        {
            AllBeatmaps = ladder
        };
    }

    public Dictionary<DifficultyPreset, Beatmap> RegenerateWithSeed(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int newSeed,
        Action<GenerationProgress>? onProgress = null,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(tempo);

        return RegenerateInternal(
            features,
            tempo,
            newSeed,
            onProgress,
            baseProgress: 0.0f,
            spanProgress: 1.0f,
            emitComplete: true,
            focusMode: focusMode);
    }

    public (Dictionary<DifficultyPreset, Beatmap> ClassicBeatmaps, List<Beatmap> AllBeatmaps) RegenerateFullSetWithSeed(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int newSeed,
        Action<GenerationProgress>? onProgress = null,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(tempo);

        Dictionary<DifficultyPreset, Beatmap> classic = RegenerateInternal(
            features,
            tempo,
            newSeed,
            onProgress,
            baseProgress: 0.0f,
            spanProgress: 0.25f,
            emitComplete: false,
            focusMode: focusMode);

        List<Beatmap> ladder = GenerateStarLadderInternal(
            features,
            tempo,
            newSeed,
            onProgress,
            baseProgress: 0.25f,
            spanProgress: 0.75f,
            focusMode: focusMode);

        return (classic, ladder);
    }

    private Dictionary<DifficultyPreset, Beatmap> RegenerateInternal(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int seed,
        Action<GenerationProgress>? onProgress,
        float baseProgress,
        float spanProgress,
        bool emitComplete,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        DifficultyPreset[] presets =
        [
            DifficultyPreset.Easy,
            DifficultyPreset.Normal,
            DifficultyPreset.Hard
        ];

        var beatmaps = new Dictionary<DifficultyPreset, Beatmap>(presets.Length);

        for (int i = 0; i < presets.Length; i++)
        {
            DifficultyPreset preset = presets[i];
            float stageProgress = baseProgress + spanProgress * ((i + 0.5f) / presets.Length);
            onProgress?.Invoke(new GenerationProgress($"Generating {preset}", stageProgress));

            (float ar, float cs, float od, float hp, float sv) = GetPresetParameters(preset);
            List<SelectedNoteEvent> selected = _onsetSelector.Select(features, tempo, preset, focusMode);
            int diffSeed = unchecked(seed + ((int)preset * 1009) + ((int)focusMode * 7919));
            List<HitObject> placed = _flowPlacer.Place(selected, tempo, preset, cs, sv, diffSeed);

            var timingPoints = tempo.TimingPoints is { Count: > 0 }
                ? new List<TimingPoint>(tempo.TimingPoints)
                : new List<TimingPoint> { new(0.0, 500.0) };

            var map = new Beatmap
            {
                Id = $"generated-{preset.ToString().ToLowerInvariant()}-{seed}",
                Difficulty = preset,
                DifficultyName = preset.ToString(),
                Creator = FormatCreatorLabel(focusMode),
                Ar = ar,
                Cs = cs,
                Od = od,
                Hp = hp,
                SliderVelocity = sv,
                Seed = seed,
                TimingPoints = timingPoints,
                Objects = placed
            };

            map.HpDrainMultiplier = HpSystem.CalibrateDrainMultiplier(map);
            map.StarRating = _starRatingCalculator.ComputeStarRating(map);

            beatmaps[preset] = map;
        }

        if (emitComplete)
            onProgress?.Invoke(new GenerationProgress("Complete", 1.0f));

        return beatmaps;
    }

    private List<Beatmap> GenerateStarLadderInternal(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int seed,
        Action<GenerationProgress>? onProgress,
        float baseProgress,
        float spanProgress,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        StarTierSpec[] specs = BuildStarTierSpecs();
        var results = new List<Beatmap>(specs.Length);
        var baseTimingPoints = tempo.TimingPoints is { Count: > 0 }
            ? tempo.TimingPoints
            : [new TimingPoint(0.0, 500.0)];

        double prevSr = 0.0;

        for (int i = 0; i < specs.Length; i++)
        {
            StarTierSpec spec = specs[i];
            float stageProgress = baseProgress + spanProgress * ((i + 0.5f) / specs.Length);
            onProgress?.Invoke(new GenerationProgress($"Generating {spec.Name} ({spec.TargetStarRating:F0}★)", stageProgress));

            int tierSeed = unchecked(seed + (spec.TierNumber * 1009) + ((int)focusMode * 7919) + 37);
            double desiredSr = i == 0
                ? spec.TargetStarRating
                : System.Math.Max(spec.TargetStarRating, prevSr + 0.55);
            Beatmap map = BuildCalibratedTierMap(features, tempo, baseTimingPoints, spec, desiredSr, tierSeed, seed, focusMode);
            map.Creator = FormatCreatorLabel(focusMode);

            prevSr = map.StarRating;
            results.Add(map);
        }

        onProgress?.Invoke(new GenerationProgress("Complete", 1.0f));
        return results;
    }

    private static string FormatCreatorLabel(BeatmapFocusMode focusMode) => focusMode switch
    {
        BeatmapFocusMode.Vocals => "IA DSP v4 · Voz",
        BeatmapFocusMode.Melody => "IA DSP v4 · Melodia",
        BeatmapFocusMode.Beat => "IA DSP v4 · Batida",
        _ => "IA DSP v4 · Automático"
    };

    private Beatmap BuildCalibratedTierMap(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        IReadOnlyList<TimingPoint> baseTimingPoints,
        StarTierSpec spec,
        double targetSr,
        int tierSeed,
        int setSeed,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        List<SelectedNoteEvent> events = _onsetSelector.Select(features, tempo, spec.OnsetProfile, focusMode);
        Beatmap bestMap = PlaceAndScore(events, tempo, baseTimingPoints, spec, spec.BasePlacement, tierSeed, setSeed);

        // On silent or near-empty clips, never hallucinate notes or waste calibration cycles.
        if (events.Count < 4 || bestMap.StarRating <= 0.01)
            return bestMap;

        bestMap = CalibratePlacementToTargetSr(events, tempo, baseTimingPoints, spec, targetSr, tierSeed, setSeed, bestMap);

        // If a high-star tier (7★–9★) on a slower/sparse track still falls meaningfully below target SR,
        // unlock verified high-energy chorus 1/4 accents (still strictly prominence & energy gated — zero quiet spam!)
        // and allow spaced high-star streams/jumps so Master (8★) and Godmode (9★) reach their full star range.
        if (spec.TargetStarRating >= 6.5 && bestMap.StarRating < targetSr - 0.35)
        {
            float relax = spec.TargetStarRating >= 8.5 ? 0.55f : (spec.TargetStarRating >= 7.5 ? 0.68f : 0.80f);
            OnsetSelectionProfile denseChorusProfile = spec.OnsetProfile with
            {
                SignalKStd = System.Math.Max(0.56f, spec.OnsetProfile.SignalKStd * 0.82f),
                SignalFloorFrac = System.Math.Max(0.09f, spec.OnsetProfile.SignalFloorFrac * 0.78f),
                QuarterMinP95Frac = System.Math.Max(0.24f, spec.OnsetProfile.QuarterMinP95Frac * relax),
                QuarterVocalFrac = System.Math.Max(0.22f, spec.OnsetProfile.QuarterVocalFrac * relax),
                QuarterPercFrac = System.Math.Max(0.22f, spec.OnsetProfile.QuarterPercFrac * relax),
                QuarterBurstPercFrac = System.Math.Max(0.26f, spec.OnsetProfile.QuarterBurstPercFrac * relax),
                MinIoiFloorMs = spec.TargetStarRating >= 8.5 ? 62.0 : (spec.TargetStarRating >= 7.5 ? 68.0 : 76.0),
                MaxBurstLength = spec.TargetStarRating >= 8.5 ? 12 : (spec.TargetStarRating >= 7.5 ? 10 : 9),
                AllowBursts = true,
                ReduceChorusSliders = true
            };

            List<SelectedNoteEvent> chorusEvents = _onsetSelector.Select(features, tempo, denseChorusProfile, focusMode);
            if (chorusEvents.Count >= events.Count)
            {
                PlacementProfile boostedPlacement = spec.BasePlacement with
                {
                    StreamSpacingFactor = spec.TargetStarRating >= 8.5 ? 2.85f : (spec.TargetStarRating >= 7.5 ? 2.25f : spec.BasePlacement.StreamSpacingFactor)
                };
                Beatmap chorusCandidate = PlaceAndScore(chorusEvents, tempo, baseTimingPoints, spec, boostedPlacement, tierSeed, setSeed);
                chorusCandidate = CalibratePlacementToTargetSr(chorusEvents, tempo, baseTimingPoints, spec with { BasePlacement = boostedPlacement }, targetSr, tierSeed, setSeed, chorusCandidate);
                if (System.Math.Abs(chorusCandidate.StarRating - targetSr) < System.Math.Abs(bestMap.StarRating - targetSr))
                {
                    bestMap = chorusCandidate;
                    events = chorusEvents;
                }
            }
        }

        // Slow/sparse-track musical accent rescue for Expert–Godmode (6★–9★):
        // When a track has few raw notes/s (e.g., slow ballad or 1/1-beat groove) so full cross-screen jumps
        // still hit the playfield ceiling below targetSr, add beat-grid-locked musical chorus doubles/bursts
        // ONLY anchored to real high-energy hits (zero quiet-section or off-beat spam!).
        if (spec.TargetStarRating >= 5.8 && bestMap.StarRating < targetSr - 0.35)
        {
            List<TimingPoint> normTp = TimingPointUtility.Normalize(baseTimingPoints);
            int maxPass = spec.TargetStarRating >= 8.0 ? 3 : 2;
            List<SelectedNoteEvent> workingEvents = events;

            for (int subPass = 1; subPass <= maxPass && bestMap.StarRating < targetSr - 0.30; subPass++)
            {
                List<SelectedNoteEvent> accented = AddMusicalChorusGridAccents(workingEvents, normTp, spec.TargetStarRating, subPass);
                if (accented.Count <= workingEvents.Count)
                    break;

                PlacementProfile accentPlacement = spec.BasePlacement with
                {
                    StreamSpacingFactor = spec.TargetStarRating >= 8.5 ? 3.10f : (spec.TargetStarRating >= 7.5 ? 2.35f : 1.65f)
                };

                Beatmap subCandidate = PlaceAndScore(accented, tempo, baseTimingPoints, spec, accentPlacement, tierSeed, setSeed);
                subCandidate = CalibratePlacementToTargetSr(accented, tempo, baseTimingPoints, spec with { BasePlacement = accentPlacement }, targetSr, tierSeed, setSeed, subCandidate);

                if (subCandidate.StarRating > bestMap.StarRating ||
                    System.Math.Abs(subCandidate.StarRating - targetSr) < System.Math.Abs(bestMap.StarRating - targetSr))
                {
                    bestMap = subCandidate;
                    workingEvents = accented;
                }
            }
        }

        return bestMap;
    }

    /// <summary>
    /// Enriches loud, high-energy musical phrases on slow/sparse tracks for 6★–9★ difficulties by adding
    /// strictly beat-grid-locked 1/2-beat or 1/4-beat rhythmic echoes/bursts anchored directly to existing
    /// verified musical hits. Quiet passages and intros are never touched.
    /// </summary>
    private static List<SelectedNoteEvent> AddMusicalChorusGridAccents(
        List<SelectedNoteEvent> source,
        List<TimingPoint> timingPoints,
        double targetSr,
        int pass)
    {
        if (source.Count < 2)
            return source;

        double minEnergy = pass == 1 ? 0.44 : (pass == 2 ? 0.34 : 0.28);
        double minIoiMs = targetSr >= 8.5 ? 78.0 : (targetSr >= 7.5 ? 92.0 : 112.0);
        int maxRunAdded = pass >= 2 && targetSr >= 8.0 ? 3 : 1;

        var result = new List<SelectedNoteEvent>(source.Count * 2);
        for (int i = 0; i < source.Count; i++)
        {
            SelectedNoteEvent curr = source[i];
            if (curr.Kind == RawEventKind.Spinner)
            {
                result.Add(curr);
                continue;
            }

            // On high-star sparse passages, turn long chorus sliders into crisp jump heads so the grid accent fits cleanly
            bool nextExists = i + 1 < source.Count;
            double nextStartMs = nextExists ? source[i + 1].TimeMs : curr.TimeMs + 1000.0;
            bool nextIsSpinner = nextExists && source[i + 1].Kind == RawEventKind.Spinner;

            TimingPoint tp = TimingPointUtility.GetAt(timingPoints, curr.TimeMs);
            double beatMs = tp.BeatLengthMs;
            double desiredStep = pass == 1
                ? System.Math.Max(minIoiMs, beatMs * 0.5)
                : System.Math.Max(minIoiMs, beatMs * 0.25);

            bool eligibleForAccent = !nextIsSpinner
                && curr.Energy01 >= minEnergy
                && (nextStartMs - curr.TimeMs) >= desiredStep * 1.85;

            if (eligibleForAccent && curr.Kind == RawEventKind.Slider && curr.DurationMs >= desiredStep)
            {
                result.Add(curr with { Kind = RawEventKind.Circle, DurationMs = 0.0, Repeats = 1 });
            }
            else
            {
                result.Add(curr);
            }

            if (!eligibleForAccent)
                continue;

            double anchorEnd = curr.Kind == RawEventKind.Slider && curr.DurationMs < desiredStep
                ? curr.TimeMs + curr.DurationMs
                : curr.TimeMs;

            int added = 0;
            double t = curr.TimeMs + desiredStep;
            while (added < maxRunAdded && t > anchorEnd + minIoiMs * 0.85 && t <= nextStartMs - desiredStep * 0.85)
            {
                bool markStream = desiredStep <= beatMs * 0.30 && (added > 0 || maxRunAdded >= 3);
                result.Add(curr with
                {
                    TimeMs = t,
                    DurationMs = 0.0,
                    Kind = RawEventKind.Circle,
                    Repeats = 1,
                    Strength = curr.Strength * 0.88f,
                    IsStreamStep = markStream,
                    IsPhraseStart = false
                });
                added++;
                t += desiredStep;
            }
        }

        result.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return result;
    }

    private Beatmap CalibratePlacementToTargetSr(
        List<SelectedNoteEvent> events,
        TempoAnalysisResult tempo,
        IReadOnlyList<TimingPoint> baseTimingPoints,
        StarTierSpec spec,
        double targetSr,
        int tierSeed,
        int setSeed,
        Beatmap initialMap)
    {
        Beatmap best = initialMap;
        double bestErr = System.Math.Abs(best.StarRating - targetSr);
        if (bestErr <= 0.20)
            return best;

        float scaleLo = 0.20f;
        float scaleHi = spec.TargetStarRating >= 8.0 ? 6.50f : (spec.TargetStarRating >= 6.0 ? 5.20f : 3.20f);
        float scale = 1.0f;

        if (best.StarRating < targetSr)
            scaleLo = 1.0f;
        else
            scaleHi = 1.0f;

        for (int iter = 0; iter < 7; iter++)
        {
            double ratio = best.StarRating > 0.05 ? targetSr / best.StarRating : 1.5;
            if (iter == 0)
            {
                // Initial proportional jump based on sqrt(distance) relationship in Aim strain
                float proposed = scale * (float)System.Math.Clamp(ratio * ratio, 0.25, 4.0);
                scale = System.Math.Clamp(proposed, scaleLo, scaleHi);
            }
            else
            {
                scale = 0.5f * (scaleLo + scaleHi);
            }

            float nextSpacing = System.Math.Clamp(spec.BasePlacement.SpacingScale * scale, 0.22f, 8.50f);
            double nextSpeedCap = System.Math.Clamp(spec.BasePlacement.MaxSpeedCap * System.Math.Max(0.40, scale), 0.28, 9.50);
            float nextSharpness = scale > 1.15f
                ? System.Math.Clamp(spec.BasePlacement.JumpAngleSharpness + 0.22f * (scale - 1.0f), 0f, 1f)
                : System.Math.Clamp(spec.BasePlacement.JumpAngleSharpness * System.Math.Min(1f, scale), 0f, 1f);
            float nextStreamSpace = System.Math.Clamp(spec.BasePlacement.StreamSpacingFactor * (0.65f + 0.35f * scale), 0.72f, 3.80f);

            PlacementProfile trialProfile = spec.BasePlacement with
            {
                SpacingScale = nextSpacing,
                MaxSpeedCap = nextSpeedCap,
                JumpAngleSharpness = nextSharpness,
                StreamSpacingFactor = nextStreamSpace
            };

            Beatmap candidate = PlaceAndScore(events, tempo, baseTimingPoints, spec, trialProfile, tierSeed, setSeed);
            double err = System.Math.Abs(candidate.StarRating - targetSr);
            if (err < bestErr)
            {
                best = candidate;
                bestErr = err;
            }

            if (err <= 0.18)
                break;

            if (candidate.StarRating < targetSr)
                scaleLo = scale;
            else
                scaleHi = scale;

            if (scaleHi - scaleLo < 0.04f)
                break;
        }

        return best;
    }

    private Beatmap PlaceAndScore(
        List<SelectedNoteEvent> events,
        TempoAnalysisResult tempo,
        IReadOnlyList<TimingPoint> baseTimingPoints,
        StarTierSpec spec,
        PlacementProfile placement,
        int tierSeed,
        int setSeed)
    {
        List<HitObject> placed = _flowPlacer.Place(events, tempo, placement, spec.Cs, spec.Sv, tierSeed);

        var map = new Beatmap
        {
            Id = $"generated-t{spec.TierNumber}-{spec.Name.ToLowerInvariant()}-{setSeed}",
            Difficulty = spec.BasePreset,
            DifficultyName = spec.Name,
            Creator = "IA DSP v4",
            Ar = spec.Ar,
            Cs = spec.Cs,
            Od = spec.Od,
            Hp = spec.Hp,
            SliderVelocity = spec.Sv,
            Seed = setSeed,
            TimingPoints = new List<TimingPoint>(baseTimingPoints),
            Objects = placed
        };

        map.HpDrainMultiplier = HpSystem.CalibrateDrainMultiplier(map);
        map.StarRating = _starRatingCalculator.ComputeStarRating(map);
        return map;
    }

    private static StarTierSpec[] BuildStarTierSpecs()
    {
        OnsetSelectionProfile easyOnset = OnsetSelectionProfile.FromPreset(DifficultyPreset.Easy);
        OnsetSelectionProfile normalOnset = OnsetSelectionProfile.FromPreset(DifficultyPreset.Normal);
        OnsetSelectionProfile hardOnset = OnsetSelectionProfile.FromPreset(DifficultyPreset.Hard);

        // Insane (5★): crisp vocal/melody phrasing with strictly acoustic-verified 1/4 syncopations (ZERO noise spam!)
        OnsetSelectionProfile insaneOnset = hardOnset with
        {
            SignalKStd = 0.88f,
            SignalFloorFrac = 0.15f,
            VocalKStd = 0.90f,
            VocalFloorFrac = 0.16f,
            QuarterMinP95Frac = 0.52f,
            QuarterVocalFrac = 0.48f,
            QuarterPercFrac = 0.50f,
            QuarterBurstPercFrac = 0.54f,
            MinIoiFloorMs = 88.0,
            MaxBurstLength = 7,
            AllowBursts = true
        };

        // Expert / Extra (6★–7★): same clean musical precision + jump circles on chorus punches
        OnsetSelectionProfile expertOnset = insaneOnset with
        {
            QuarterMinP95Frac = 0.48f,
            QuarterVocalFrac = 0.44f,
            QuarterPercFrac = 0.46f,
            QuarterBurstPercFrac = 0.50f,
            MinIoiFloorMs = 80.0,
            MaxBurstLength = 8,
            ReduceChorusSliders = true
        };

        // Master / Godmode (8★–9★): peak musical clarity + full-screen cross-playfield jumps & verified bursts
        OnsetSelectionProfile masterOnset = expertOnset with
        {
            SignalKStd = 0.84f,
            SignalFloorFrac = 0.14f,
            QuarterMinP95Frac = 0.44f,
            QuarterVocalFrac = 0.40f,
            QuarterPercFrac = 0.42f,
            QuarterBurstPercFrac = 0.46f,
            MinIoiFloorMs = 70.0,
            MaxBurstLength = 10,
            ReduceChorusSliders = true
        };

        return
        [
            new StarTierSpec(1, "Easy",    DifficultyPreset.Easy,   2.0,  5.5f, 3.3f, 4.5f, 3.2f, 1.10f, easyOnset,
                new PlacementProfile(DifficultyPreset.Easy,   0.62, 0.72f, 0.12f, 0.90f, 4, 1.0, 48f)),

            new StarTierSpec(2, "Normal",  DifficultyPreset.Normal, 3.0,  7.2f, 3.8f, 6.2f, 4.5f, 1.40f, normalOnset,
                new PlacementProfile(DifficultyPreset.Normal, 0.86, 0.96f, 0.32f, 0.95f, 6, 1.0, 48f)),

            new StarTierSpec(3, "Hard",    DifficultyPreset.Hard,   4.0,  8.5f, 4.0f, 7.5f, 5.5f, 1.70f, hardOnset,
                new PlacementProfile(DifficultyPreset.Hard,   1.02, 1.05f, 0.45f, 0.98f, 8, 2.0, 46f)),

            new StarTierSpec(4, "Insane",  DifficultyPreset.Hard,   5.0,  9.2f, 4.2f, 8.2f, 6.0f, 1.95f, insaneOnset,
                new PlacementProfile(DifficultyPreset.Hard,   1.48, 1.52f, 0.66f, 1.12f, 8, 2.0, 44f)),

            new StarTierSpec(5, "Expert",  DifficultyPreset.Hard,   6.0,  9.5f, 4.4f, 8.7f, 6.5f, 2.20f, expertOnset,
                new PlacementProfile(DifficultyPreset.Hard,   2.05, 2.05f, 0.78f, 1.28f, 8, 2.0, 42f)),

            new StarTierSpec(6, "Extra",   DifficultyPreset.Hard,   7.0,  9.7f, 4.6f, 9.1f, 7.0f, 2.40f, expertOnset,
                new PlacementProfile(DifficultyPreset.Hard,   2.75, 2.65f, 0.86f, 1.55f, 8, 2.0, 40f)),

            new StarTierSpec(7, "Master",  DifficultyPreset.Hard,   8.0,  9.9f, 4.8f, 9.5f, 7.5f, 2.65f, masterOnset,
                new PlacementProfile(DifficultyPreset.Hard,   3.55, 3.30f, 0.94f, 2.05f, 8, 2.0, 38f)),

            new StarTierSpec(8, "Godmode", DifficultyPreset.Hard,   9.0, 10.0f, 5.0f, 9.8f, 8.0f, 2.90f, masterOnset,
                new PlacementProfile(DifficultyPreset.Hard,   4.80, 4.20f, 1.00f, 2.75f, 8, 2.0, 36f))
        ];
    }

    private static (float Ar, float Cs, float Od, float Hp, float Sv) GetPresetParameters(DifficultyPreset preset) => preset switch
    {
        DifficultyPreset.Easy => (5.0f, 3.0f, 4.0f, 3.0f, 1.0f),
        DifficultyPreset.Normal => (7.5f, 4.0f, 6.5f, 5.0f, 1.4f),
        DifficultyPreset.Hard => (9.0f, 4.5f, 8.0f, 6.5f, 1.8f),
        _ => (7.5f, 4.0f, 6.5f, 5.0f, 1.4f)
    };
}

internal static class TimingPointUtility
{
    public static List<TimingPoint> Normalize(IReadOnlyList<TimingPoint>? raw)
    {
        var points = new List<TimingPoint>();
        if (raw is not null)
        {
            foreach (TimingPoint tp in raw)
            {
                if (double.IsFinite(tp.StartTimeMs) && double.IsFinite(tp.BeatLengthMs) && tp.BeatLengthMs > 10.0)
                    points.Add(new TimingPoint(tp.StartTimeMs, System.Math.Clamp(tp.BeatLengthMs, 100.0, 2000.0)));
            }
        }

        if (points.Count == 0)
            points.Add(new TimingPoint(0.0, 500.0));
        else
            points.Sort(static (a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));

        return points;
    }

    public static TimingPoint GetAt(List<TimingPoint> sortedPoints, double timeMs) =>
        sortedPoints[GetIndexAt(sortedPoints, timeMs)];

    public static int GetIndexAt(List<TimingPoint> sortedPoints, double timeMs)
    {
        int bestIdx = 0;
        for (int i = 0; i < sortedPoints.Count; i++)
        {
            if (sortedPoints[i].StartTimeMs <= timeMs)
                bestIdx = i;
            else
                break;
        }
        return bestIdx;
    }
}
