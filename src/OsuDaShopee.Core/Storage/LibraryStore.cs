using System.Text;
using System.Text.Json;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Core.Storage;

public sealed class LibrarySongEntry
{
    public BeatmapSetMetadata Metadata { get; init; } = new();
    public string FolderPath { get; init; } = string.Empty;
    public string AudioFilePath { get; init; } = string.Empty;
    public string? CoverFilePath { get; init; }
    public Dictionary<DifficultyPreset, Beatmap> Beatmaps { get; set; } = new();
    public Dictionary<DifficultyPreset, PlayScoreRecord> BestScores { get; set; } = new();
    public bool IsBuiltInDemo { get; init; }
}

/// <summary>
/// Manages local persistence for imported songs under <c>./Library/&lt;songId&gt;/</c>,
/// user settings in <c>./settings.json</c>, and built-in demo personal bests.
/// </summary>
public sealed class LibraryStore
{
    private const string LibraryFolderName = "Library";
    private const string SettingsFileName = "settings.json";
    private const string DemoScoresFileName = "demo-scores.json";
    private const string AudioFileName = "audio.mp3";
    private const string CoverFileName = "cover.bin";
    private const string MetadataFileName = "metadata.json";
    private const string ScoresFileName = "scores.json";

    public LibraryStore(string rootDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);

        RootDirectory = Path.GetFullPath(rootDir);
        LibraryDirectory = Path.Combine(RootDirectory, LibraryFolderName);
        SettingsFilePath = Path.Combine(RootDirectory, SettingsFileName);
    }

    public string RootDirectory { get; }
    public string LibraryDirectory { get; }
    public string SettingsFilePath { get; }

    public UserSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
            return new UserSettings();

        try
        {
            string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            return UserSettings.FromJson(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UserSettings();
        }
    }

    public void SaveSettings(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        WriteTextAtomic(SettingsFilePath, settings.ToJson());
    }

    public Dictionary<DifficultyPreset, PlayScoreRecord> LoadDemoScores()
    {
        string path = Path.Combine(RootDirectory, DemoScoresFileName);
        return LoadScoresFile(path);
    }

    public List<LibrarySongEntry> LoadAllSongs()
    {
        var entries = new List<LibrarySongEntry>();
        if (!Directory.Exists(LibraryDirectory))
            return entries;

        string[] directories;
        try
        {
            directories = Directory.GetDirectories(LibraryDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return entries;
        }

        foreach (string dir in directories)
        {
            LibrarySongEntry? entry = TryLoadSongFolder(dir);
            if (entry is not null)
                entries.Add(entry);
        }

        entries.Sort(static (a, b) =>
        {
            DateTime ta = Directory.Exists(a.FolderPath) ? Directory.GetCreationTimeUtc(a.FolderPath) : DateTime.MinValue;
            DateTime tb = Directory.Exists(b.FolderPath) ? Directory.GetCreationTimeUtc(b.FolderPath) : DateTime.MinValue;
            int timeCmp = tb.CompareTo(ta);
            return timeCmp != 0
                ? timeCmp
                : StringComparer.OrdinalIgnoreCase.Compare(a.Metadata.SongId, b.Metadata.SongId);
        });

        return entries;
    }

    public LibrarySongEntry SaveImportedSong(
        string sourceMp3Path,
        BeatmapSetMetadata metadata,
        byte[]? coverArtBytes,
        Dictionary<DifficultyPreset, Beatmap> beatmaps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceMp3Path);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(beatmaps);

        if (!File.Exists(sourceMp3Path))
            throw new FileNotFoundException($"Source MP3 file not found: '{sourceMp3Path}'.", sourceMp3Path);

        if (beatmaps.Count == 0)
            throw new ArgumentException("At least one beatmap difficulty is required.", nameof(beatmaps));

        Directory.CreateDirectory(LibraryDirectory);

        string songId = ResolveUniqueSongId(metadata.SongId, metadata.Title);
        string folderPath = Path.Combine(LibraryDirectory, songId);
        Directory.CreateDirectory(folderPath);

        string audioPath = Path.Combine(folderPath, AudioFileName);
        File.Copy(sourceMp3Path, audioPath, overwrite: true);

        bool hasCover = coverArtBytes is { Length: > 0 };
        string? coverPath = null;
        if (hasCover)
        {
            coverPath = Path.Combine(folderPath, CoverFileName);
            WriteBytesAtomic(coverPath, coverArtBytes!);
        }

        metadata.SongId = songId;
        metadata.HasCoverArt = hasCover;

        WriteTextAtomic(
            Path.Combine(folderPath, MetadataFileName),
            JsonSerializer.Serialize(metadata, BeatmapJson.Options));

        var savedBeatmaps = new Dictionary<DifficultyPreset, Beatmap>(beatmaps.Count);
        foreach ((DifficultyPreset diff, Beatmap map) in beatmaps)
        {
            savedBeatmaps[diff] = map;
            WriteTextAtomic(
                Path.Combine(folderPath, GetDifficultyFileName(diff)),
                JsonSerializer.Serialize(map, BeatmapJson.Options));
        }

        var emptyScores = new Dictionary<DifficultyPreset, PlayScoreRecord>();
        WriteTextAtomic(
            Path.Combine(folderPath, ScoresFileName),
            JsonSerializer.Serialize(emptyScores, BeatmapJson.Options));

        return new LibrarySongEntry
        {
            Metadata = metadata,
            FolderPath = folderPath,
            AudioFilePath = audioPath,
            CoverFilePath = coverPath,
            Beatmaps = savedBeatmaps,
            BestScores = emptyScores,
            IsBuiltInDemo = false
        };
    }

    public void SaveRegeneratedBeatmaps(LibrarySongEntry entry, Dictionary<DifficultyPreset, Beatmap> newBeatmaps)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(newBeatmaps);

        if (newBeatmaps.Count == 0)
            throw new ArgumentException("At least one beatmap difficulty is required.", nameof(newBeatmaps));

        entry.Beatmaps = new Dictionary<DifficultyPreset, Beatmap>(newBeatmaps);
        if (entry.IsBuiltInDemo || string.IsNullOrWhiteSpace(entry.FolderPath))
            return;

        Directory.CreateDirectory(entry.FolderPath);
        foreach ((DifficultyPreset diff, Beatmap map) in newBeatmaps)
        {
            WriteTextAtomic(
                Path.Combine(entry.FolderPath, GetDifficultyFileName(diff)),
                JsonSerializer.Serialize(map, BeatmapJson.Options));
        }
    }

    public bool SaveBestScore(LibrarySongEntry entry, DifficultyPreset difficulty, PlayScoreRecord score)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(score);

        if (entry.BestScores.TryGetValue(difficulty, out PlayScoreRecord? existing) &&
            score.Score <= existing.Score)
        {
            return false;
        }

        entry.BestScores[difficulty] = score;

        string scoresPath = entry.IsBuiltInDemo
            ? Path.Combine(RootDirectory, DemoScoresFileName)
            : Path.Combine(entry.FolderPath, ScoresFileName);

        if (!string.IsNullOrWhiteSpace(scoresPath))
        {
            WriteTextAtomic(scoresPath, JsonSerializer.Serialize(entry.BestScores, BeatmapJson.Options));
        }

        return true;
    }

    public void DeleteSong(LibrarySongEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsBuiltInDemo || string.IsNullOrWhiteSpace(entry.FolderPath))
            return;

        if (Directory.Exists(entry.FolderPath))
            Directory.Delete(entry.FolderPath, recursive: true);
    }

    private LibrarySongEntry? TryLoadSongFolder(string folderPath)
    {
        try
        {
            string metadataPath = Path.Combine(folderPath, MetadataFileName);
            string audioPath = Path.Combine(folderPath, AudioFileName);
            if (!File.Exists(metadataPath) || !File.Exists(audioPath))
                return null;

            string metadataJson = File.ReadAllText(metadataPath, Encoding.UTF8);
            BeatmapSetMetadata? metadata = JsonSerializer.Deserialize<BeatmapSetMetadata>(metadataJson, BeatmapJson.Options);
            if (metadata is null)
                return null;

            if (string.IsNullOrWhiteSpace(metadata.SongId))
                metadata.SongId = Path.GetFileName(folderPath);

            var beatmaps = new Dictionary<DifficultyPreset, Beatmap>(3);
            foreach (DifficultyPreset diff in Enum.GetValues<DifficultyPreset>())
            {
                string diffPath = Path.Combine(folderPath, GetDifficultyFileName(diff));
                if (!File.Exists(diffPath))
                    continue;

                string mapJson = File.ReadAllText(diffPath, Encoding.UTF8);
                Beatmap? map = JsonSerializer.Deserialize<Beatmap>(mapJson, BeatmapJson.Options);
                if (map is null)
                    return null;

                beatmaps[diff] = map;
            }

            if (beatmaps.Count == 0)
                return null;

            string coverPathCandidate = Path.Combine(folderPath, CoverFileName);
            string? coverPath = File.Exists(coverPathCandidate) ? coverPathCandidate : null;
            metadata.HasCoverArt = coverPath is not null;

            Dictionary<DifficultyPreset, PlayScoreRecord> scores = LoadScoresFile(Path.Combine(folderPath, ScoresFileName));

            return new LibrarySongEntry
            {
                Metadata = metadata,
                FolderPath = folderPath,
                AudioFilePath = audioPath,
                CoverFilePath = coverPath,
                Beatmaps = beatmaps,
                BestScores = scores,
                IsBuiltInDemo = false
            };
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<DifficultyPreset, PlayScoreRecord> LoadScoresFile(string path)
    {
        if (!File.Exists(path))
            return new Dictionary<DifficultyPreset, PlayScoreRecord>();

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<Dictionary<DifficultyPreset, PlayScoreRecord>>(json, BeatmapJson.Options)
                ?? new Dictionary<DifficultyPreset, PlayScoreRecord>();
        }
        catch
        {
            return new Dictionary<DifficultyPreset, PlayScoreRecord>();
        }
    }

    private string ResolveUniqueSongId(string? preferredSongId, string? title)
    {
        if (!string.IsNullOrWhiteSpace(preferredSongId))
        {
            string cleanPreferred = SanitizeFolderToken(preferredSongId, 48);
            if (!string.IsNullOrWhiteSpace(cleanPreferred) &&
                !Directory.Exists(Path.Combine(LibraryDirectory, cleanPreferred)))
            {
                return cleanPreferred;
            }
        }

        string slug = SanitizeFolderToken(title, 28);
        if (string.IsNullOrWhiteSpace(slug))
            slug = "track";

        string candidate;
        do
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];
            candidate = $"{slug}-{suffix}";
        }
        while (Directory.Exists(Path.Combine(LibraryDirectory, candidate)));

        return candidate;
    }

    private static string SanitizeFolderToken(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(System.Math.Min(maxLen, raw.Length));
        bool lastWasDash = false;
        foreach (char ch in raw.Trim())
        {
            if (sb.Length >= maxLen)
                break;

            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasDash = false;
            }
            else if ((ch == '-' || ch == '_' || ch == ' ') && sb.Length > 0 && !lastWasDash)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static string GetDifficultyFileName(DifficultyPreset preset) => preset switch
    {
        DifficultyPreset.Easy => "easy.json",
        DifficultyPreset.Normal => "normal.json",
        DifficultyPreset.Hard => "hard.json",
        _ => $"{preset.ToString().ToLowerInvariant()}.json"
    };

    private static void WriteTextAtomic(string targetPath, string content)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Encoding.UTF8);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tempPath);
            throw;
        }
    }

    private static void WriteBytesAtomic(string targetPath, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tempPath);
            throw;
        }
    }

    private static void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
