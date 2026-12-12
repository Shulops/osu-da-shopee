using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OsuDaShopee.Core.Beatmaps;

[Flags]
public enum HitSoundFlags
{
    None = 0,
    Normal = 1,
    Whistle = 2,
    Finish = 4,
    Clap = 8
}

public enum DifficultyPreset
{
    Easy,
    Normal,
    Hard
}

/// <summary>
/// Selects which musical layer the procedural beatmap generator prioritizes.
/// </summary>
public enum BeatmapFocusMode
{
    /// <summary>Balanced automatic mapping combining beat, melody, and vocals.</summary>
    Auto,
    /// <summary>Focused on vocal rhythm, lyrics cadence, and sustained sung phrases.</summary>
    Vocals,
    /// <summary>Focused on instrumental melody, synths, guitars, and harmonic pitch lines.</summary>
    Melody,
    /// <summary>Focused on drums, kick/snare groove, and percussive transients.</summary>
    Beat
}

public enum SliderCurveType
{
    Linear,
    Bezier,
    CatmullRom,
    PerfectCircle
}

public enum Grade
{
    SS,
    S,
    A,
    B,
    C,
    D
}

/// <summary>
/// A timing control point defining local beat duration and BPM from <see cref="StartTimeMs"/> onward.
/// </summary>
public sealed record TimingPoint(double StartTimeMs, double BeatLengthMs)
{
    public double Bpm => BeatLengthMs > 0 ? 60000.0 / BeatLengthMs : 120.0;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(HitCircle), "circle")]
[JsonDerivedType(typeof(Slider), "slider")]
[JsonDerivedType(typeof(Spinner), "spinner")]
public abstract class HitObject
{
    public double StartTimeMs { get; set; }
    public Vector2 Position { get; set; }
    public bool NewCombo { get; set; }
    public int ComboNumber { get; set; }
    public int ComboColorIndex { get; set; }
    public HitSoundFlags HitSound { get; set; }

    public virtual double EndTimeMs
    {
        get => StartTimeMs;
        set { }
    }
}

public sealed class HitCircle : HitObject
{
}

public sealed class Slider : HitObject
{
    public SliderCurveType CurveType { get; set; }
    public List<Vector2> ControlPoints { get; set; } = new();
    public int Repeats { get; set; } = 1;
    public double PixelLength { get; set; }
    public override double EndTimeMs { get; set; }
    public List<double> TickTimesMs { get; set; } = new();
    public List<HitSoundFlags> EdgeHitSounds { get; set; } = new();
}

public sealed class Spinner : HitObject
{
    public override double EndTimeMs { get; set; }
}

public sealed class Beatmap
{
    private static readonly TimingPoint DefaultTimingPoint = new(0.0, 500.0);

    public string Id { get; set; } = string.Empty;
    public DifficultyPreset Difficulty { get; set; }
    public string DifficultyName { get; set; } = string.Empty;
    public bool IsImportedOsu { get; set; }
    public string Creator { get; set; } = string.Empty;
    public float Ar { get; set; }
    public float Cs { get; set; }
    public float Od { get; set; }
    public float Hp { get; set; }
    public float HpDrainMultiplier { get; set; } = 1.0f;
    public float SliderVelocity { get; set; } = 1.4f;
    public double StarRating { get; set; }
    public int Seed { get; set; }
    public List<TimingPoint> TimingPoints { get; set; } = new();
    public List<HitObject> Objects { get; set; } = new();

    [JsonIgnore]
    public string DisplayDifficultyName =>
        string.IsNullOrWhiteSpace(DifficultyName) ? Difficulty.ToString() : DifficultyName;

    /// <summary>
    /// Returns the latest timing point at or before <paramref name="timeMs"/>, the earliest timing point if
    /// <paramref name="timeMs"/> precedes all points, or a 120 BPM fallback when none exist.
    /// </summary>
    public TimingPoint GetTimingPointAt(double timeMs)
    {
        if (TimingPoints.Count == 0)
            return DefaultTimingPoint;

        TimingPoint? latest = null;
        TimingPoint earliest = TimingPoints[0];

        foreach (TimingPoint tp in TimingPoints)
        {
            if (tp.StartTimeMs <= timeMs && (latest is null || tp.StartTimeMs >= latest.StartTimeMs))
                latest = tp;

            if (tp.StartTimeMs < earliest.StartTimeMs)
                earliest = tp;
        }

        return latest ?? earliest;
    }
}

public sealed class BeatmapSetMetadata
{
    public string SongId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public double DurationMs { get; set; }
    public double MinBpm { get; set; }
    public double MaxBpm { get; set; }
    public double PreviewTimeMs { get; set; }
    public float[] WaveformPeaks { get; set; } = Array.Empty<float>();
    public bool HasCoverArt { get; set; }
    public bool IsImportedOsu { get; set; }
    public int GeneratorVersion { get; set; } = 1;
    public BeatmapFocusMode FocusMode { get; set; } = BeatmapFocusMode.Auto;
    public double LocalAudioOffsetMs { get; set; }
}

public sealed class PlayScoreRecord
{
    public string BeatmapId { get; set; } = string.Empty;
    public DifficultyPreset Difficulty { get; set; }
    public long Score { get; set; }
    public int MaxCombo { get; set; }
    public double Accuracy { get; set; }
    public double Pp { get; set; }
    public string ModsLabel { get; set; } = string.Empty;
    public Grade Grade { get; set; }
    public int Count300 { get; set; }
    public int Count100 { get; set; }
    public int Count50 { get; set; }
    public int CountMiss { get; set; }
    public double MeanHitErrorMs { get; set; }
    public DateTime PlayedAtUtc { get; set; }
}

/// <summary>
/// Persisted snapshot of a player's favorited procedural beatmap generation so they can freely
/// experiment with new layouts and restore their preferred generation in one click.
/// </summary>
public sealed class FavoriteBeatmapSnapshot
{
    public int Seed { get; set; }
    public int GeneratorVersion { get; set; }
    public DateTime SavedAtUtc { get; set; }
    public Dictionary<DifficultyPreset, Beatmap> Beatmaps { get; set; } = new();
    public List<Beatmap> AllBeatmaps { get; set; } = new();
}

/// <summary>
/// Shared JSON configuration for beatmap models so <see cref="Vector2"/> fields and polymorphic
/// <see cref="HitObject"/> lists round-trip cleanly.
/// </summary>
public static class BeatmapJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            IncludeFields = true,
            PropertyNameCaseInsensitive = true
        };
        options.Converters.Add(new Vector2JsonConverter());
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

public sealed class Vector2JsonConverter : JsonConverter<Vector2>
{
    public override Vector2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected StartObject when reading Vector2, got {reader.TokenType}.");

        float x = 0f;
        float y = 0f;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return new Vector2(x, y);

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException($"Expected PropertyName when reading Vector2, got {reader.TokenType}.");

            string? name = reader.GetString();
            if (!reader.Read())
                throw new JsonException("Unexpected end of JSON while reading Vector2.");

            if (string.Equals(name, "x", StringComparison.OrdinalIgnoreCase))
                x = reader.GetSingle();
            else if (string.Equals(name, "y", StringComparison.OrdinalIgnoreCase))
                y = reader.GetSingle();
            else
                reader.Skip();
        }

        throw new JsonException("Unexpected end of JSON while reading Vector2.");
    }

    public override void Write(Utf8JsonWriter writer, Vector2 value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", float.IsFinite(value.X) ? value.X : 0f);
        writer.WriteNumber("y", float.IsFinite(value.Y) ? value.Y : 0f);
        writer.WriteEndObject();
    }
}
