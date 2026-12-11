using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;

namespace OsuDaShopee.Core.Generator;

public readonly record struct GenerationProgress(string StageName, float Progress01);

public sealed record BeatmapGenerationResult(
    TempoAnalysisResult Tempo,
    SpectralFeatures Features,
    Dictionary<DifficultyPreset, Beatmap> Beatmaps);

/// <summary>
/// End-to-end offline procedural beatmap generator: STFT/HPSS analysis, variable-BPM detection,
/// difficulty-scaled onset selection, ergonomic flow placement, HP drain calibration, and star rating.
/// </summary>
public sealed class BeatmapGeneratorPipeline
{
    public const int CurrentGeneratorVersion = 2;

    private readonly SpectralAnalyzer _spectralAnalyzer = new();
    private readonly TempoDetector _tempoDetector = new();
    private readonly OnsetSelector _onsetSelector = new();
    private readonly FlowPlacer _flowPlacer = new();
    private readonly StarRatingCalculator _starRatingCalculator = new();

    public BeatmapGenerationResult GenerateFromMonoPcm(
        ReadOnlySpan<float> monoSamples,
        int sampleRate,
        int seed,
        Action<GenerationProgress>? onProgress = null)
    {
        onProgress?.Invoke(new GenerationProgress("Analyzing Spectrum", 0f));

        SpectralFeatures features = _spectralAnalyzer.Analyze(
            monoSamples,
            sampleRate,
            p => onProgress?.Invoke(new GenerationProgress("Analyzing Spectrum", 0.45f * p)));

        onProgress?.Invoke(new GenerationProgress("Detecting Tempo", 0.45f));
        TempoAnalysisResult tempo = _tempoDetector.Detect(features);
        onProgress?.Invoke(new GenerationProgress("Detecting Tempo", 0.60f));

        Dictionary<DifficultyPreset, Beatmap> beatmaps = RegenerateInternal(
            features,
            tempo,
            seed,
            onProgress,
            baseProgress: 0.60f,
            spanProgress: 0.40f);

        return new BeatmapGenerationResult(tempo, features, beatmaps);
    }

    public Dictionary<DifficultyPreset, Beatmap> RegenerateWithSeed(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int newSeed,
        Action<GenerationProgress>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(tempo);

        return RegenerateInternal(
            features,
            tempo,
            newSeed,
            onProgress,
            baseProgress: 0.0f,
            spanProgress: 1.0f);
    }

    private Dictionary<DifficultyPreset, Beatmap> RegenerateInternal(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        int seed,
        Action<GenerationProgress>? onProgress,
        float baseProgress,
        float spanProgress)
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
            List<SelectedNoteEvent> selected = _onsetSelector.Select(features, tempo, preset);
            int diffSeed = unchecked(seed + ((int)preset * 1009));
            List<HitObject> placed = _flowPlacer.Place(selected, tempo, preset, cs, sv, diffSeed);

            var timingPoints = tempo.TimingPoints is { Count: > 0 }
                ? new List<TimingPoint>(tempo.TimingPoints)
                : new List<TimingPoint> { new(0.0, 500.0) };

            var map = new Beatmap
            {
                Id = $"generated-{preset.ToString().ToLowerInvariant()}-{seed}",
                Difficulty = preset,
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

        onProgress?.Invoke(new GenerationProgress("Complete", 1.0f));
        return beatmaps;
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
