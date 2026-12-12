using System.Text;
using System.Text.Json;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Core.Storage;

public sealed class LibrarySongEntry
{
    public BeatmapSetMetadata Metadata { get; init; } = new();
    public string FolderPath { get; init; } = string.Empty;
    public string AudioFilePath { get; init; } = string.Empty;
    public string? CoverFilePath { get; init; }
    public Dictionary<DifficultyPreset, Beatmap> Beatmaps { get; set; } = new();
    public List<Beatmap> AllBeatmaps { get; set; } = new();
    public Dictionary<DifficultyPreset, PlayScoreRecord> BestScores { get; set; } = new();
    public Dictionary<string, PlayScoreRecord> BestScoresById { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<PlayScoreRecord>> ScoreHistoryById { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsBuiltInDemo { get; init; }
    public bool HasFavoriteGeneration { get; set; }
    public int? FavoriteGenerationSeed { get; set; }

    public bool IsCurrentGenerationFavorited
    {
        get
        {
            if (!HasFavoriteGeneration || FavoriteGenerationSeed is not { } favSeed)
                return false;

            IReadOnlyList<Beatmap> maps = GetOrderedBeatmaps();
            return maps.Count > 0 && maps[0].Seed == favSeed;
        }
    }

    public IReadOnlyList<Beatmap> GetOrderedBeatmaps()
    {
        if (AllBeatmaps.Count > 0)
            return AllBeatmaps;

        var list = new List<Beatmap>(Beatmaps.Count);
        foreach (DifficultyPreset diff in new[] { DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard })
        {
            if (Beatmaps.TryGetValue(diff, out Beatmap? m))
                list.Add(m);
        }
        return list;
    }

    public PlayScoreRecord? GetBestScore(Beatmap map)
    {
        if (!string.IsNullOrWhiteSpace(map.Id) && BestScoresById.TryGetValue(map.Id, out PlayScoreRecord? byId))
            return byId;

        if (!map.IsImportedOsu && AllBeatmaps.Count <= 3 && BestScores.TryGetValue(map.Difficulty, out PlayScoreRecord? byDiff))
            return byDiff;

        return null;
    }

    public IReadOnlyList<PlayScoreRecord> GetScoreHistory(Beatmap map)
    {
        string key = !string.IsNullOrWhiteSpace(map.Id) ? map.Id : map.DisplayDifficultyName;
        if (ScoreHistoryById.TryGetValue(key, out List<PlayScoreRecord>? list) && list.Count > 0)
            return list;

        PlayScoreRecord? best = GetBestScore(map);
        return best is not null ? new[] { best } : Array.Empty<PlayScoreRecord>();
    }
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
    private const string ScoresByIdFileName = "scores-by-id.json";
    private const string ScoreHistoryFileName = "score-history.json";
    private const string DemoScoreHistoryFileName = "demo-score-history.json";
    private const string ReplaysFolderName = "replays";
    private const string DemoReplaysFolderName = "DemoReplays";
    private const int MaxScoreHistoryPerDifficulty = 10;
    private const string OsuBeatmapsFileName = "osu-beatmaps.json";
    private const string GeneratedAllBeatmapsFileName = "generated-beatmaps.json";
    private const string FavoriteGenerationFileName = "favorite-generation.json";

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

    public Dictionary<string, List<PlayScoreRecord>> LoadDemoScoreHistory()
    {
        string path = Path.Combine(RootDirectory, DemoScoreHistoryFileName);
        return LoadScoreHistoryFile(path);
    }

    public void SaveSongMetadata(LibrarySongEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Metadata.LocalAudioOffsetMs = System.Math.Clamp(entry.Metadata.LocalAudioOffsetMs, -150.0, 150.0);

        if (entry.IsBuiltInDemo || string.IsNullOrWhiteSpace(entry.FolderPath))
            return;

        Directory.CreateDirectory(entry.FolderPath);
        WriteTextAtomic(
            Path.Combine(entry.FolderPath, MetadataFileName),
            JsonSerializer.Serialize(entry.Metadata, BeatmapJson.Options));
    }

    public void SaveReplay(LibrarySongEntry entry, ReplayData replay)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(replay);

        string? path = GetReplayFilePath(entry, replay.BeatmapId);
        if (string.IsNullOrWhiteSpace(path))
            return;

        WriteTextAtomic(path, JsonSerializer.Serialize(replay, BeatmapJson.Options));
    }

    public ReplayData? LoadReplay(LibrarySongEntry entry, string beatmapId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? path = GetReplayFilePath(entry, beatmapId);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<ReplayData>(json, BeatmapJson.Options);
        }
        catch
        {
            return null;
        }
    }

    public bool HasReplay(LibrarySongEntry entry, string beatmapId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string? path = GetReplayFilePath(entry, beatmapId);
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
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
        Dictionary<DifficultyPreset, Beatmap> beatmaps,
        IReadOnlyList<Beatmap>? allBeatmaps = null)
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

        List<Beatmap> orderedAll;
        if (allBeatmaps is { Count: > 0 })
        {
            orderedAll = allBeatmaps.OrderBy(b => b.StarRating).ThenBy(b => b.DisplayDifficultyName, StringComparer.OrdinalIgnoreCase).ToList();
            WriteTextAtomic(
                Path.Combine(folderPath, GeneratedAllBeatmapsFileName),
                JsonSerializer.Serialize(orderedAll, BeatmapJson.Options));
        }
        else
        {
            orderedAll = OrderByDifficultyAndSr(savedBeatmaps.Values);
        }

        var emptyScores = new Dictionary<DifficultyPreset, PlayScoreRecord>();
        WriteTextAtomic(
            Path.Combine(folderPath, ScoresFileName),
            JsonSerializer.Serialize(emptyScores, BeatmapJson.Options));

        var emptyScoresById = new Dictionary<string, PlayScoreRecord>(StringComparer.OrdinalIgnoreCase);
        WriteTextAtomic(
            Path.Combine(folderPath, ScoresByIdFileName),
            JsonSerializer.Serialize(emptyScoresById, BeatmapJson.Options));

        return new LibrarySongEntry
        {
            Metadata = metadata,
            FolderPath = folderPath,
            AudioFilePath = audioPath,
            CoverFilePath = coverPath,
            Beatmaps = savedBeatmaps,
            AllBeatmaps = orderedAll,
            BestScores = emptyScores,
            BestScoresById = emptyScoresById,
            IsBuiltInDemo = false
        };
    }

    public LibrarySongEntry SaveImportedOsz(
        byte[] audioBytes,
        string audioExtension,
        BeatmapSetMetadata metadata,
        byte[]? coverArtBytes,
        IReadOnlyList<Beatmap> beatmaps)
    {
        ArgumentNullException.ThrowIfNull(audioBytes);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(beatmaps);

        if (audioBytes.Length == 0)
            throw new ArgumentException("Audio data cannot be empty.", nameof(audioBytes));
        if (beatmaps.Count == 0)
            throw new ArgumentException("At least one osu!standard beatmap is required.", nameof(beatmaps));

        Directory.CreateDirectory(LibraryDirectory);

        string songId = ResolveUniqueSongId(metadata.SongId, metadata.Title);
        string folderPath = Path.Combine(LibraryDirectory, songId);
        Directory.CreateDirectory(folderPath);

        string cleanExt = string.IsNullOrWhiteSpace(audioExtension) ? ".mp3" : audioExtension.Trim().ToLowerInvariant();
        if (!cleanExt.StartsWith('.')) cleanExt = "." + cleanExt;
        string audioPath = Path.Combine(folderPath, "audio" + cleanExt);
        WriteBytesAtomic(audioPath, audioBytes);

        bool hasCover = coverArtBytes is { Length: > 0 };
        string? coverPath = null;
        if (hasCover)
        {
            coverPath = Path.Combine(folderPath, CoverFileName);
            WriteBytesAtomic(coverPath, coverArtBytes!);
        }

        metadata.SongId = songId;
        metadata.HasCoverArt = hasCover;
        metadata.IsImportedOsu = true;

        var ordered = beatmaps.OrderBy(b => b.StarRating).ThenBy(b => b.DisplayDifficultyName, StringComparer.OrdinalIgnoreCase).ToList();
        var presetMap = new Dictionary<DifficultyPreset, Beatmap>();
        foreach (Beatmap map in ordered)
            presetMap[map.Difficulty] = map;

        WriteTextAtomic(
            Path.Combine(folderPath, MetadataFileName),
            JsonSerializer.Serialize(metadata, BeatmapJson.Options));

        WriteTextAtomic(
            Path.Combine(folderPath, OsuBeatmapsFileName),
            JsonSerializer.Serialize(ordered, BeatmapJson.Options));

        var emptyScoresById = new Dictionary<string, PlayScoreRecord>(StringComparer.OrdinalIgnoreCase);
        WriteTextAtomic(
            Path.Combine(folderPath, ScoresByIdFileName),
            JsonSerializer.Serialize(emptyScoresById, BeatmapJson.Options));

        return new LibrarySongEntry
        {
            Metadata = metadata,
            FolderPath = folderPath,
            AudioFilePath = audioPath,
            CoverFilePath = coverPath,
            Beatmaps = presetMap,
            AllBeatmaps = ordered,
            BestScores = new Dictionary<DifficultyPreset, PlayScoreRecord>(),
            BestScoresById = emptyScoresById,
            IsBuiltInDemo = false
        };
    }

    public void SaveRegeneratedBeatmaps(
        LibrarySongEntry entry,
        Dictionary<DifficultyPreset, Beatmap> newBeatmaps,
        IReadOnlyList<Beatmap>? allBeatmaps = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(newBeatmaps);

        if (newBeatmaps.Count == 0)
            throw new ArgumentException("At least one beatmap difficulty is required.", nameof(newBeatmaps));

        entry.Beatmaps = new Dictionary<DifficultyPreset, Beatmap>(newBeatmaps);
        entry.AllBeatmaps = allBeatmaps is { Count: > 0 }
            ? allBeatmaps.OrderBy(b => b.StarRating).ThenBy(b => b.DisplayDifficultyName, StringComparer.OrdinalIgnoreCase).ToList()
            : OrderByDifficultyAndSr(newBeatmaps.Values);
        if (entry.IsBuiltInDemo || string.IsNullOrWhiteSpace(entry.FolderPath))
            return;

        Directory.CreateDirectory(entry.FolderPath);
        WriteTextAtomic(
            Path.Combine(entry.FolderPath, MetadataFileName),
            JsonSerializer.Serialize(entry.Metadata, BeatmapJson.Options));
        foreach ((DifficultyPreset diff, Beatmap map) in newBeatmaps)
        {
            WriteTextAtomic(
                Path.Combine(entry.FolderPath, GetDifficultyFileName(diff)),
                JsonSerializer.Serialize(map, BeatmapJson.Options));
        }

        if (allBeatmaps is { Count: > 0 })
        {
            WriteTextAtomic(
                Path.Combine(entry.FolderPath, GeneratedAllBeatmapsFileName),
                JsonSerializer.Serialize(entry.AllBeatmaps, BeatmapJson.Options));
        }
    }

    public bool SaveFavoriteGeneration(LibrarySongEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsBuiltInDemo || entry.Metadata.IsImportedOsu || string.IsNullOrWhiteSpace(entry.FolderPath))
            return false;

        IReadOnlyList<Beatmap> ordered = entry.GetOrderedBeatmaps();
        if (ordered.Count == 0 && entry.Beatmaps.Count == 0)
            return false;

        int seed = ordered.Count > 0 ? ordered[0].Seed : entry.Beatmaps.Values.First().Seed;
        var snapshot = new FavoriteBeatmapSnapshot
        {
            Seed = seed,
            GeneratorVersion = entry.Metadata.GeneratorVersion,
            SavedAtUtc = DateTime.UtcNow,
            Beatmaps = new Dictionary<DifficultyPreset, Beatmap>(entry.Beatmaps),
            AllBeatmaps = new List<Beatmap>(ordered)
        };

        Directory.CreateDirectory(entry.FolderPath);
        WriteTextAtomic(
            Path.Combine(entry.FolderPath, FavoriteGenerationFileName),
            JsonSerializer.Serialize(snapshot, BeatmapJson.Options));

        entry.HasFavoriteGeneration = true;
        entry.FavoriteGenerationSeed = seed;
        return true;
    }

    public bool RestoreFavoriteGeneration(LibrarySongEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsBuiltInDemo || entry.Metadata.IsImportedOsu || string.IsNullOrWhiteSpace(entry.FolderPath))
            return false;

        string favPath = Path.Combine(entry.FolderPath, FavoriteGenerationFileName);
        if (!File.Exists(favPath))
        {
            entry.HasFavoriteGeneration = false;
            entry.FavoriteGenerationSeed = null;
            return false;
        }

        try
        {
            string json = File.ReadAllText(favPath, Encoding.UTF8);
            FavoriteBeatmapSnapshot? snapshot = JsonSerializer.Deserialize<FavoriteBeatmapSnapshot>(json, BeatmapJson.Options);
            if (snapshot is null || (snapshot.Beatmaps.Count == 0 && snapshot.AllBeatmaps.Count == 0))
                return false;

            var restoredClassic = snapshot.Beatmaps.Count > 0
                ? new Dictionary<DifficultyPreset, Beatmap>(snapshot.Beatmaps)
                : snapshot.AllBeatmaps.GroupBy(b => b.Difficulty).ToDictionary(g => g.Key, g => g.First());

            if (snapshot.GeneratorVersion > 0)
                entry.Metadata.GeneratorVersion = snapshot.GeneratorVersion;

            SaveRegeneratedBeatmaps(entry, restoredClassic, snapshot.AllBeatmaps.Count > 0 ? snapshot.AllBeatmaps : null);

            entry.HasFavoriteGeneration = true;
            entry.FavoriteGenerationSeed = snapshot.Seed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool SaveBestScoreById(LibrarySongEntry entry, Beatmap beatmap, PlayScoreRecord score)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(beatmap);
        ArgumentNullException.ThrowIfNull(score);

        string key = !string.IsNullOrWhiteSpace(beatmap.Id) ? beatmap.Id : beatmap.DisplayDifficultyName;
        RecordScoreHistory(entry, key, score);

        if (!beatmap.IsImportedOsu && entry.AllBeatmaps.Count <= 3)
        {
            bool improved = SaveBestScore(entry, beatmap.Difficulty, score);
            if (improved && !string.IsNullOrWhiteSpace(beatmap.Id))
                entry.BestScoresById[beatmap.Id] = score;
            return improved;
        }

        if (entry.BestScoresById.TryGetValue(key, out PlayScoreRecord? existing) && score.Score <= existing.Score)
            return false;

        entry.BestScoresById[key] = score;
        if (!entry.IsBuiltInDemo && !string.IsNullOrWhiteSpace(entry.FolderPath))
        {
            string path = Path.Combine(entry.FolderPath, ScoresByIdFileName);
            WriteTextAtomic(path, JsonSerializer.Serialize(entry.BestScoresById, BeatmapJson.Options));
        }

        return true;
    }

    private void RecordScoreHistory(LibrarySongEntry entry, string key, PlayScoreRecord score)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        if (!entry.ScoreHistoryById.TryGetValue(key, out List<PlayScoreRecord>? list))
        {
            list = new List<PlayScoreRecord>();
            entry.ScoreHistoryById[key] = list;
        }

        list.Add(score);
        list.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : b.PlayedAtUtc.CompareTo(a.PlayedAtUtc);
        });
        if (list.Count > MaxScoreHistoryPerDifficulty)
            list.RemoveRange(MaxScoreHistoryPerDifficulty, list.Count - MaxScoreHistoryPerDifficulty);

        string historyPath = entry.IsBuiltInDemo
            ? Path.Combine(RootDirectory, DemoScoreHistoryFileName)
            : (!string.IsNullOrWhiteSpace(entry.FolderPath) ? Path.Combine(entry.FolderPath, ScoreHistoryFileName) : string.Empty);

        if (!string.IsNullOrWhiteSpace(historyPath))
        {
            WriteTextAtomic(historyPath, JsonSerializer.Serialize(entry.ScoreHistoryById, BeatmapJson.Options));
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
            string? audioPath = FindAudioFileInFolder(folderPath);
            if (!File.Exists(metadataPath) || audioPath is null)
                return null;

            string metadataJson = File.ReadAllText(metadataPath, Encoding.UTF8);
            BeatmapSetMetadata? metadata = JsonSerializer.Deserialize<BeatmapSetMetadata>(metadataJson, BeatmapJson.Options);
            if (metadata is null)
                return null;

            if (string.IsNullOrWhiteSpace(metadata.SongId))
                metadata.SongId = Path.GetFileName(folderPath);

            var beatmaps = new Dictionary<DifficultyPreset, Beatmap>(3);
            var allBeatmaps = new List<Beatmap>();

            string osuMapsPath = Path.Combine(folderPath, OsuBeatmapsFileName);
            if (File.Exists(osuMapsPath))
            {
                string osuJson = File.ReadAllText(osuMapsPath, Encoding.UTF8);
                List<Beatmap>? loadedList = JsonSerializer.Deserialize<List<Beatmap>>(osuJson, BeatmapJson.Options);
                if (loadedList is not null)
                {
                    foreach (Beatmap map in loadedList)
                    {
                        map.IsImportedOsu = true;
                        allBeatmaps.Add(map);
                        beatmaps[map.Difficulty] = map;
                    }
                    allBeatmaps.Sort(static (a, b) => a.StarRating.CompareTo(b.StarRating));
                }
            }
            else
            {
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

                string genAllPath = Path.Combine(folderPath, GeneratedAllBeatmapsFileName);
                if (File.Exists(genAllPath))
                {
                    string genAllJson = File.ReadAllText(genAllPath, Encoding.UTF8);
                    List<Beatmap>? loadedLadder = JsonSerializer.Deserialize<List<Beatmap>>(genAllJson, BeatmapJson.Options);
                    if (loadedLadder is { Count: > 0 })
                    {
                        loadedLadder.Sort(static (a, b) => a.StarRating.CompareTo(b.StarRating));
                        allBeatmaps = loadedLadder;
                    }
                    else
                    {
                        allBeatmaps = OrderByDifficultyAndSr(beatmaps.Values);
                    }
                }
                else
                {
                    allBeatmaps = OrderByDifficultyAndSr(beatmaps.Values);
                }
            }

            if (allBeatmaps.Count == 0)
                return null;

            string coverPathCandidate = Path.Combine(folderPath, CoverFileName);
            string? coverPath = File.Exists(coverPathCandidate) ? coverPathCandidate : null;
            metadata.HasCoverArt = coverPath is not null;

            Dictionary<DifficultyPreset, PlayScoreRecord> scores = LoadScoresFile(Path.Combine(folderPath, ScoresFileName));
            Dictionary<string, PlayScoreRecord> scoresById = LoadScoresByIdFile(Path.Combine(folderPath, ScoresByIdFileName));
            Dictionary<string, List<PlayScoreRecord>> scoreHistory = LoadScoreHistoryFile(Path.Combine(folderPath, ScoreHistoryFileName));
            (bool hasFavorite, int? favoriteSeed) = TryReadFavoriteGenerationMeta(Path.Combine(folderPath, FavoriteGenerationFileName));

            return new LibrarySongEntry
            {
                Metadata = metadata,
                FolderPath = folderPath,
                AudioFilePath = audioPath,
                CoverFilePath = coverPath,
                Beatmaps = beatmaps,
                AllBeatmaps = allBeatmaps,
                BestScores = scores,
                BestScoresById = scoresById,
                ScoreHistoryById = scoreHistory,
                IsBuiltInDemo = false,
                HasFavoriteGeneration = hasFavorite,
                FavoriteGenerationSeed = favoriteSeed
            };
        }
        catch
        {
            return null;
        }
    }

    private static (bool HasFavorite, int? Seed) TryReadFavoriteGenerationMeta(string path)
    {
        if (!File.Exists(path))
            return (false, null);

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("Seed", out JsonElement seedElem) && seedElem.TryGetInt32(out int seed))
                return (true, seed);

            return (true, null);
        }
        catch
        {
            return (false, null);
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

    private static Dictionary<string, PlayScoreRecord> LoadScoresByIdFile(string path)
    {
        if (!File.Exists(path))
            return new Dictionary<string, PlayScoreRecord>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, PlayScoreRecord>>(json, BeatmapJson.Options);
            return loaded is not null
                ? new Dictionary<string, PlayScoreRecord>(loaded, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, PlayScoreRecord>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, PlayScoreRecord>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static Dictionary<string, List<PlayScoreRecord>> LoadScoreHistoryFile(string path)
    {
        if (!File.Exists(path))
            return new Dictionary<string, List<PlayScoreRecord>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, List<PlayScoreRecord>>>(json, BeatmapJson.Options);
            return loaded is not null
                ? new Dictionary<string, List<PlayScoreRecord>>(loaded, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<PlayScoreRecord>>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, List<PlayScoreRecord>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private string? GetReplayFilePath(LibrarySongEntry entry, string beatmapId)
    {
        string baseDir = entry.IsBuiltInDemo
            ? Path.Combine(RootDirectory, DemoReplaysFolderName)
            : (!string.IsNullOrWhiteSpace(entry.FolderPath) ? Path.Combine(entry.FolderPath, ReplaysFolderName) : string.Empty);

        if (string.IsNullOrWhiteSpace(baseDir))
            return null;

        string safeToken = SanitizeFolderToken(beatmapId, 64);
        if (string.IsNullOrWhiteSpace(safeToken))
            safeToken = "default";

        return Path.Combine(baseDir, $"{safeToken}.json");
    }

    private static string? FindAudioFileInFolder(string folderPath)
    {
        string mp3 = Path.Combine(folderPath, AudioFileName);
        if (File.Exists(mp3))
            return mp3;

        foreach (string ext in new[] { ".wav", ".ogg", ".m4a" })
        {
            string candidate = Path.Combine(folderPath, "audio" + ext);
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static List<Beatmap> OrderByDifficultyAndSr(IEnumerable<Beatmap> maps) =>
        maps.OrderBy(m => (int)m.Difficulty).ThenBy(m => m.StarRating).ToList();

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
