using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Storage;

namespace OsuDaShopee.Core.Tests;

public class LibraryAndSettingsTests
{
    [Fact]
    public void LibraryStore_SaveAndLoadRoundTrip_CopiesMp3AndPreservesPolymorphicBeatmapsAndBestScores()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string sourceMp3 = Path.Combine(tempRoot, "source_track.mp3");
            byte[] dummyMp3Bytes = "ID3-DUMMY-MP3-PAYLOAD-FOR-STORAGE-TEST"u8.ToArray();
            File.WriteAllBytes(sourceMp3, dummyMp3Bytes);

            byte[] dummyCover = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0x04];

            var metadata = new BeatmapSetMetadata
            {
                SongId = string.Empty,
                Title = "夜に駆ける / Racing Into The Night",
                Artist = "YOASOBI",
                Album = "THE BOOK",
                DurationMs = 260_123.5,
                MinBpm = 130.0,
                MaxBpm = 130.0,
                PreviewTimeMs = 64_500.0,
                WaveformPeaks = [0.2f, 0.65f, 0.95f, 0.4f],
                HasCoverArt = true
            };

            var beatmaps = new Dictionary<DifficultyPreset, Beatmap>
            {
                [DifficultyPreset.Easy] = CreateSampleBeatmap("map-easy", DifficultyPreset.Easy, 5.0f, 3.0f, 101),
                [DifficultyPreset.Normal] = CreateSampleBeatmap("map-normal", DifficultyPreset.Normal, 7.5f, 4.0f, 202),
                [DifficultyPreset.Hard] = CreateSampleBeatmap("map-hard", DifficultyPreset.Hard, 9.0f, 4.5f, 303)
            };

            var store = new LibraryStore(tempRoot);
            LibrarySongEntry saved = store.SaveImportedSong(sourceMp3, metadata, dummyCover, beatmaps);

            // Delete original source MP3 to confirm library owns an independent copy
            File.Delete(sourceMp3);
            Assert.False(File.Exists(sourceMp3));

            Assert.False(saved.IsBuiltInDemo);
            Assert.True(File.Exists(saved.AudioFilePath));
            Assert.Equal(dummyMp3Bytes, File.ReadAllBytes(saved.AudioFilePath));
            Assert.NotNull(saved.CoverFilePath);
            Assert.True(File.Exists(saved.CoverFilePath));
            Assert.Equal(dummyCover, File.ReadAllBytes(saved.CoverFilePath!));

            List<LibrarySongEntry> loaded = store.LoadAllSongs();
            LibrarySongEntry entry = Assert.Single(loaded);

            Assert.Equal(saved.Metadata.SongId, entry.Metadata.SongId);
            Assert.Equal("夜に駆ける / Racing Into The Night", entry.Metadata.Title);
            Assert.Equal("YOASOBI", entry.Metadata.Artist);
            Assert.True(entry.Metadata.HasCoverArt);
            Assert.True(File.Exists(entry.AudioFilePath));
            Assert.NotNull(entry.CoverFilePath);
            Assert.True(File.Exists(entry.CoverFilePath));
            Assert.Equal([0.2f, 0.65f, 0.95f, 0.4f], entry.Metadata.WaveformPeaks);

            Assert.Equal(3, entry.Beatmaps.Count);
            foreach (DifficultyPreset diff in new[] { DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard })
            {
                Beatmap map = entry.Beatmaps[diff];
                Assert.Equal(3, map.Objects.Count);

                HitCircle circle = Assert.IsType<HitCircle>(map.Objects[0]);
                Assert.Equal(new Vector2(128.5f, 240.25f), circle.Position);

                Slider slider = Assert.IsType<Slider>(map.Objects[1]);
                Assert.Equal(SliderCurveType.Bezier, slider.CurveType);
                Assert.Equal(3, slider.ControlPoints.Count);
                Assert.Equal(new Vector2(280.5f, 295.75f), slider.ControlPoints[1]);
                Assert.Equal(2, slider.Repeats);

                Spinner spinner = Assert.IsType<Spinner>(map.Objects[2]);
                Assert.Equal(new Vector2(256f, 192f), spinner.Position);
                Assert.Equal(7500.0, spinner.EndTimeMs);
            }

            // Personal best score tracking: initial stores, lower ignores, higher replaces
            var initialScore = new PlayScoreRecord
            {
                BeatmapId = entry.Beatmaps[DifficultyPreset.Normal].Id,
                Difficulty = DifficultyPreset.Normal,
                Score = 450_000,
                MaxCombo = 42,
                Accuracy = 95.4,
                Grade = Grade.A,
                Count300 = 30,
                Count100 = 4,
                Count50 = 1,
                CountMiss = 0,
                MeanHitErrorMs = -3.2,
                PlayedAtUtc = new DateTime(2026, 12, 11, 4, 0, 0, DateTimeKind.Utc)
            };
            Assert.True(store.SaveBestScore(entry, DifficultyPreset.Normal, initialScore));

            var lowerScore = new PlayScoreRecord
            {
                BeatmapId = entry.Beatmaps[DifficultyPreset.Normal].Id,
                Difficulty = DifficultyPreset.Normal,
                Score = 320_000,
                MaxCombo = 25,
                Accuracy = 88.0,
                Grade = Grade.B,
                Count300 = 24,
                Count100 = 6,
                Count50 = 3,
                CountMiss = 2,
                MeanHitErrorMs = 8.1,
                PlayedAtUtc = new DateTime(2026, 12, 11, 4, 5, 0, DateTimeKind.Utc)
            };
            Assert.False(store.SaveBestScore(entry, DifficultyPreset.Normal, lowerScore));

            var higherScore = new PlayScoreRecord
            {
                BeatmapId = entry.Beatmaps[DifficultyPreset.Normal].Id,
                Difficulty = DifficultyPreset.Normal,
                Score = 780_500,
                MaxCombo = 60,
                Accuracy = 99.1,
                Grade = Grade.S,
                Count300 = 34,
                Count100 = 1,
                Count50 = 0,
                CountMiss = 0,
                MeanHitErrorMs = 0.8,
                PlayedAtUtc = new DateTime(2026, 12, 11, 4, 10, 0, DateTimeKind.Utc)
            };
            Assert.True(store.SaveBestScore(entry, DifficultyPreset.Normal, higherScore));

            List<LibrarySongEntry> reloadedAfterScore = store.LoadAllSongs();
            LibrarySongEntry scoredEntry = Assert.Single(reloadedAfterScore);
            Assert.True(scoredEntry.BestScores.TryGetValue(DifficultyPreset.Normal, out PlayScoreRecord? best));
            Assert.NotNull(best);
            Assert.Equal(780_500, best!.Score);
            Assert.Equal(Grade.S, best.Grade);

            // Regenerated beatmaps overwrite difficulty JSONs cleanly
            var regenMap = CreateSampleBeatmap("map-normal-regen", DifficultyPreset.Normal, 7.5f, 4.0f, 999);
            store.SaveRegeneratedBeatmaps(scoredEntry, new Dictionary<DifficultyPreset, Beatmap>
            {
                [DifficultyPreset.Easy] = CreateSampleBeatmap("map-easy-regen", DifficultyPreset.Easy, 5.0f, 3.0f, 998),
                [DifficultyPreset.Normal] = regenMap,
                [DifficultyPreset.Hard] = CreateSampleBeatmap("map-hard-regen", DifficultyPreset.Hard, 9.0f, 4.5f, 1000)
            });

            List<LibrarySongEntry> reloadedAfterRegen = store.LoadAllSongs();
            Assert.Equal(999, Assert.Single(reloadedAfterRegen).Beatmaps[DifficultyPreset.Normal].Seed);

            // Delete removes the folder completely
            string folder = scoredEntry.FolderPath;
            Assert.True(Directory.Exists(folder));
            store.DeleteSong(scoredEntry);
            Assert.False(Directory.Exists(folder));
            Assert.Empty(store.LoadAllSongs());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LibraryStore_SettingsRoundTrip_AndCorruptFolderResilience()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_SettingsTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var store = new LibraryStore(tempRoot);

            // Default settings when file does not exist yet
            UserSettings defaults = store.LoadSettings();
            Assert.Equal(VisualThemeId.NeonGlass, defaults.Theme);

            var custom = new UserSettings
            {
                Theme = VisualThemeId.FrutigerAero,
                RawInputEnabled = false,
                MouseSensitivity = 1.65f,
                DisableMouseButtonsInGameplay = true,
                Key1 = 65, // A
                Key2 = 83, // S
                PauseKey = 80, // P
                RetryKey = 82, // R
                MasterVolume = 0.72f,
                MusicVolume = 0.65f,
                SfxVolume = 0.95f,
                GlobalAudioOffsetMs = -18.5,
                BackgroundDim = 0.55f,
                FpsCap = FpsCapMode.Fps360,
                CursorSize = 1.35f,
                CursorTrailEnabled = false,
                NoFailEnabled = true
            };

            store.SaveSettings(custom);
            UserSettings loaded = store.LoadSettings();

            Assert.Equal(VisualThemeId.FrutigerAero, loaded.Theme);
            Assert.False(loaded.RawInputEnabled);
            Assert.Equal(1.65f, loaded.MouseSensitivity, 3);
            Assert.True(loaded.DisableMouseButtonsInGameplay);
            Assert.Equal(65, loaded.Key1);
            Assert.Equal(83, loaded.Key2);
            Assert.Equal(80, loaded.PauseKey);
            Assert.Equal(82, loaded.RetryKey);
            Assert.Equal(0.72f, loaded.MasterVolume, 3);
            Assert.Equal(0.65f, loaded.MusicVolume, 3);
            Assert.Equal(0.95f, loaded.SfxVolume, 3);
            Assert.Equal(-18.5, loaded.GlobalAudioOffsetMs, 3);
            Assert.Equal(0.55f, loaded.BackgroundDim, 3);
            Assert.Equal(FpsCapMode.Fps360, loaded.FpsCap);
            Assert.Equal(1.35f, loaded.CursorSize, 3);
            Assert.False(loaded.CursorTrailEnabled);
            Assert.True(loaded.NoFailEnabled);

            // Create malformed song subdirectories inside Library/ and ensure LoadAllSongs skips them cleanly
            string libraryDir = Path.Combine(tempRoot, "Library");
            string corruptJsonFolder = Path.Combine(libraryDir, "corrupt-json-song");
            Directory.CreateDirectory(corruptJsonFolder);
            File.WriteAllText(Path.Combine(corruptJsonFolder, "metadata.json"), "{broken json!!!");
            File.WriteAllBytes(Path.Combine(corruptJsonFolder, "audio.mp3"), [1, 2, 3]);

            string corruptDiffFolder = Path.Combine(libraryDir, "corrupt-diff-song");
            Directory.CreateDirectory(corruptDiffFolder);
            File.WriteAllText(Path.Combine(corruptDiffFolder, "metadata.json"), """{"SongId":"corrupt-diff-song","Title":"Broken Map"}""");
            File.WriteAllBytes(Path.Combine(corruptDiffFolder, "audio.mp3"), [1, 2, 3]);
            File.WriteAllText(Path.Combine(corruptDiffFolder, "easy.json"), "{invalid-beatmap-json");

            string missingAudioFolder = Path.Combine(libraryDir, "missing-audio-song");
            Directory.CreateDirectory(missingAudioFolder);
            File.WriteAllText(Path.Combine(missingAudioFolder, "metadata.json"), """{"SongId":"missing-audio-song","Title":"No Audio"}""");

            // Also save one valid song to confirm valid entries still load alongside corrupt folders
            string validMp3 = Path.Combine(tempRoot, "valid.mp3");
            File.WriteAllBytes(validMp3, "MP3-OK"u8.ToArray());
            store.SaveImportedSong(
                validMp3,
                new BeatmapSetMetadata { Title = "Valid Track", Artist = "Tester", DurationMs = 10_000 },
                coverArtBytes: null,
                new Dictionary<DifficultyPreset, Beatmap>
                {
                    [DifficultyPreset.Easy] = CreateSampleBeatmap("v-easy", DifficultyPreset.Easy, 5f, 3f, 1),
                    [DifficultyPreset.Normal] = CreateSampleBeatmap("v-normal", DifficultyPreset.Normal, 7.5f, 4f, 2),
                    [DifficultyPreset.Hard] = CreateSampleBeatmap("v-hard", DifficultyPreset.Hard, 9f, 4.5f, 3)
                });

            List<LibrarySongEntry> songs = store.LoadAllSongs();
            LibrarySongEntry validLoaded = Assert.Single(songs);
            Assert.Equal("Valid Track", validLoaded.Metadata.Title);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LibraryStore_ScoreHistoryTop10_LocalOffset_AndReplayPersistence()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_HistoryTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var store = new LibraryStore(tempRoot);
            string mp3 = Path.Combine(tempRoot, "track.mp3");
            File.WriteAllBytes(mp3, "MP3-HIST"u8.ToArray());

            Beatmap map = CreateSampleBeatmap("hist-normal", DifficultyPreset.Normal, 7.5f, 4f, 42);
            LibrarySongEntry entry = store.SaveImportedSong(
                mp3,
                new BeatmapSetMetadata { Title = "History Track", Artist = "Tester", DurationMs = 15_000 },
                coverArtBytes: null,
                new Dictionary<DifficultyPreset, Beatmap> { [DifficultyPreset.Normal] = map });

            // Save 12 scores -> should retain Top 10 sorted descending
            for (int i = 1; i <= 12; i++)
            {
                store.SaveBestScoreById(entry, map, new PlayScoreRecord
                {
                    BeatmapId = map.Id,
                    Difficulty = DifficultyPreset.Normal,
                    Score = i * 10_000,
                    Accuracy = 95.0,
                    MaxCombo = i * 10,
                    Pp = i * 5.5,
                    ModsLabel = "+HD",
                    Grade = Grade.S
                });
            }

            // Persist local audio offset
            entry.Metadata.LocalAudioOffsetMs = -25.0;
            store.SaveSongMetadata(entry);

            // Persist replay
            var rec = new ReplayRecorder();
            rec.Record(500.0, new Vector2(120f, 180f), true, false, false, false);
            rec.Record(700.0, new Vector2(220f, 190f), false, false, false, false);
            store.SaveReplay(entry, rec.BuildReplay(map.Id, entry.Metadata.SongId, GameplayMods.Hidden, false, 1.5f, new PlayScoreRecord { Score = 120_000, Accuracy = 95.0, Grade = Grade.S }));

            // Reload from disk and verify everything persisted
            LibrarySongEntry reloaded = Assert.Single(store.LoadAllSongs());
            Assert.Equal(-25.0, reloaded.Metadata.LocalAudioOffsetMs, 2);

            IReadOnlyList<PlayScoreRecord> history = reloaded.GetScoreHistory(map);
            Assert.Equal(10, history.Count);
            Assert.Equal(120_000, history[0].Score);
            Assert.Equal(30_000, history[^1].Score);
            Assert.Equal("+HD", history[0].ModsLabel);

            Assert.True(store.HasReplay(reloaded, map.Id));
            ReplayData? loadedReplay = store.LoadReplay(reloaded, map.Id);
            Assert.NotNull(loadedReplay);
            Assert.Equal(GameplayMods.Hidden, loadedReplay!.Mods);
            Assert.Equal(1.5, loadedReplay.PlaybackSpeed, 2);
            Assert.Equal(2, loadedReplay.Frames.Count);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static Beatmap CreateSampleBeatmap(string id, DifficultyPreset diff, float ar, float cs, int seed) => new()
    {
        Id = id,
        Difficulty = diff,
        Ar = ar,
        Cs = cs,
        Od = 6.5f,
        Hp = 5.0f,
        HpDrainMultiplier = 1.0f,
        SliderVelocity = 1.4f,
        StarRating = 3.25,
        Seed = seed,
        TimingPoints = [new TimingPoint(0.0, 468.75)],
        Objects =
        [
            new HitCircle
            {
                StartTimeMs = 1000.0,
                Position = new Vector2(128.5f, 240.25f),
                NewCombo = true,
                ComboNumber = 1,
                ComboColorIndex = 0,
                HitSound = HitSoundFlags.Normal
            },
            new Slider
            {
                StartTimeMs = 2000.0,
                EndTimeMs = 3000.0,
                Position = new Vector2(200f, 150f),
                NewCombo = false,
                ComboNumber = 2,
                ComboColorIndex = 0,
                HitSound = HitSoundFlags.Whistle,
                CurveType = SliderCurveType.Bezier,
                ControlPoints = [new(200f, 150f), new(280.5f, 295.75f), new(390f, 220f)],
                Repeats = 2,
                PixelLength = 210.0,
                TickTimesMs = [2250.0, 2750.0],
                EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Clap, HitSoundFlags.Normal]
            },
            new Spinner
            {
                StartTimeMs = 5000.0,
                EndTimeMs = 7500.0,
                Position = new Vector2(256f, 192f),
                NewCombo = true,
                ComboNumber = 1,
                ComboColorIndex = 1,
                HitSound = HitSoundFlags.Finish
            }
        ]
    };

    [Fact]
    public void LibraryStore_SaveAndLoadRoundTrip_PreservesEightGeneratedDifficultiesAndIndependentScores()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_Ladder_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string sourceMp3 = Path.Combine(tempRoot, "ladder_song.mp3");
            File.WriteAllBytes(sourceMp3, "DUMMY-MP3-LADDER"u8.ToArray());

            var metadata = new BeatmapSetMetadata
            {
                Title = "Star Ladder Test",
                Artist = "DSP v4",
                DurationMs = 90_000.0,
                MinBpm = 150.0,
                MaxBpm = 150.0,
                GeneratorVersion = 4
            };

            var classic = new Dictionary<DifficultyPreset, Beatmap>
            {
                [DifficultyPreset.Easy] = CreateSampleBeatmap("classic-easy", DifficultyPreset.Easy, 5.0f, 3.0f, 1),
                [DifficultyPreset.Normal] = CreateSampleBeatmap("classic-normal", DifficultyPreset.Normal, 7.5f, 4.0f, 2),
                [DifficultyPreset.Hard] = CreateSampleBeatmap("classic-hard", DifficultyPreset.Hard, 9.0f, 4.5f, 3)
            };

            string[] tierNames = ["Easy", "Normal", "Hard", "Insane", "Expert", "Extra", "Master", "Godmode"];
            var ladder = new List<Beatmap>();
            for (int i = 0; i < tierNames.Length; i++)
            {
                Beatmap m = CreateSampleBeatmap($"generated-t{i + 1}-{tierNames[i].ToLowerInvariant()}-42", i == 0 ? DifficultyPreset.Easy : (i == 1 ? DifficultyPreset.Normal : DifficultyPreset.Hard), 5.5f + i * 0.6f, 3.3f + i * 0.24f, 42);
                m.DifficultyName = tierNames[i];
                m.StarRating = 2.0 + i;
                ladder.Add(m);
            }

            var store = new LibraryStore(tempRoot);
            LibrarySongEntry saved = store.SaveImportedSong(sourceMp3, metadata, null, classic, ladder);

            Assert.Equal(8, saved.GetOrderedBeatmaps().Count);

            // Record distinct scores on Master (7★/8★) vs Godmode (9★) — both share DifficultyPreset.Hard, must NOT collide!
            Beatmap master = saved.GetOrderedBeatmaps()[6];
            Beatmap godmode = saved.GetOrderedBeatmaps()[7];
            var masterScore = new PlayScoreRecord { BeatmapId = master.Id, Score = 910_000, Accuracy = 97.5, Grade = Grade.S, MaxCombo = 120 };
            var godScore = new PlayScoreRecord { BeatmapId = godmode.Id, Score = 540_000, Accuracy = 92.1, Grade = Grade.A, MaxCombo = 80 };

            Assert.True(store.SaveBestScoreById(saved, master, masterScore));
            Assert.True(store.SaveBestScoreById(saved, godmode, godScore));

            LibrarySongEntry reloaded = Assert.Single(store.LoadAllSongs());
            Assert.Equal(8, reloaded.GetOrderedBeatmaps().Count);
            Assert.Equal("Godmode", reloaded.GetOrderedBeatmaps()[7].DifficultyName);
            Assert.Equal(910_000, reloaded.GetBestScore(reloaded.GetOrderedBeatmaps()[6])?.Score);
            Assert.Equal(540_000, reloaded.GetBestScore(reloaded.GetOrderedBeatmaps()[7])?.Score);
            Assert.Null(reloaded.GetBestScore(reloaded.GetOrderedBeatmaps()[2])); // Hard untouched
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LibraryStore_FavoriteGeneration_SavesPersistsAndRestoresExactLayoutAfterRegenerate()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_FavGen_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string sourceMp3 = Path.Combine(tempRoot, "fav_song.mp3");
            File.WriteAllBytes(sourceMp3, "DUMMY-MP3-FAV"u8.ToArray());

            var metadata = new BeatmapSetMetadata
            {
                Title = "Favorite Layout Test",
                Artist = "DSP v4",
                DurationMs = 75_000.0,
                MinBpm = 140.0,
                MaxBpm = 140.0,
                GeneratorVersion = 4
            };

            Beatmap MakeMap(string id, DifficultyPreset diff, int seed, float circleX, double sr)
            {
                Beatmap m = CreateSampleBeatmap(id, diff, 8.0f, 4.0f, seed);
                m.DifficultyName = diff.ToString();
                m.StarRating = sr;
                m.Objects[0].Position = new Vector2(circleX, 200f);
                return m;
            }

            var initialClassic = new Dictionary<DifficultyPreset, Beatmap>
            {
                [DifficultyPreset.Easy] = MakeMap("e-100", DifficultyPreset.Easy, 100, 111f, 2.0),
                [DifficultyPreset.Normal] = MakeMap("n-100", DifficultyPreset.Normal, 100, 122f, 3.0),
                [DifficultyPreset.Hard] = MakeMap("h-100", DifficultyPreset.Hard, 100, 133f, 4.0)
            };
            var initialLadder = new List<Beatmap>
            {
                MakeMap("t1-100", DifficultyPreset.Easy, 100, 111f, 2.0),
                MakeMap("t2-100", DifficultyPreset.Normal, 100, 122f, 3.0),
                MakeMap("t3-100", DifficultyPreset.Hard, 100, 133f, 4.0),
                MakeMap("t4-100", DifficultyPreset.Hard, 100, 144f, 5.0)
            };

            var store = new LibraryStore(tempRoot);
            LibrarySongEntry saved = store.SaveImportedSong(sourceMp3, metadata, null, initialClassic, initialLadder);

            Assert.False(saved.HasFavoriteGeneration);
            Assert.False(saved.IsCurrentGenerationFavorited);

            // 1. Favorite generation seed=100
            Assert.True(store.SaveFavoriteGeneration(saved));
            Assert.True(saved.HasFavoriteGeneration);
            Assert.True(saved.IsCurrentGenerationFavorited);
            Assert.Equal(100, saved.FavoriteGenerationSeed);

            // 2. Regenerate a brand new layout seed=999
            var newClassic = new Dictionary<DifficultyPreset, Beatmap>
            {
                [DifficultyPreset.Easy] = MakeMap("e-999", DifficultyPreset.Easy, 999, 311f, 2.1),
                [DifficultyPreset.Normal] = MakeMap("n-999", DifficultyPreset.Normal, 999, 322f, 3.1),
                [DifficultyPreset.Hard] = MakeMap("h-999", DifficultyPreset.Hard, 999, 333f, 4.1)
            };
            var newLadder = new List<Beatmap>
            {
                MakeMap("t1-999", DifficultyPreset.Easy, 999, 311f, 2.1),
                MakeMap("t2-999", DifficultyPreset.Normal, 999, 322f, 3.1),
                MakeMap("t3-999", DifficultyPreset.Hard, 999, 333f, 4.1),
                MakeMap("t4-999", DifficultyPreset.Hard, 999, 344f, 5.1)
            };
            store.SaveRegeneratedBeatmaps(saved, newClassic, newLadder);

            Assert.True(saved.HasFavoriteGeneration);
            Assert.False(saved.IsCurrentGenerationFavorited);
            Assert.Equal(344f, saved.GetOrderedBeatmaps()[3].Objects[0].Position.X);

            // 3. Reload from disk (simulating app restart!) and confirm favorite persists while new layout is active
            LibrarySongEntry reloaded = Assert.Single(store.LoadAllSongs());
            Assert.True(reloaded.HasFavoriteGeneration);
            Assert.Equal(100, reloaded.FavoriteGenerationSeed);
            Assert.False(reloaded.IsCurrentGenerationFavorited);
            Assert.Equal(999, reloaded.GetOrderedBeatmaps()[0].Seed);

            // 4. Restore favorite generation in 1 click -> exact seed=100 coordinates return!
            Assert.True(store.RestoreFavoriteGeneration(reloaded));
            Assert.True(reloaded.IsCurrentGenerationFavorited);
            Assert.Equal(100, reloaded.GetOrderedBeatmaps()[0].Seed);
            Assert.Equal(144f, reloaded.GetOrderedBeatmaps()[3].Objects[0].Position.X);

            // 5. Reload again to confirm restored layout persisted to disk
            LibrarySongEntry reloadedAfterRestore = Assert.Single(store.LoadAllSongs());
            Assert.True(reloadedAfterRestore.IsCurrentGenerationFavorited);
            Assert.Equal(100, reloadedAfterRestore.GetOrderedBeatmaps()[0].Seed);
            Assert.Equal(144f, reloadedAfterRestore.GetOrderedBeatmaps()[3].Objects[0].Position.X);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void UserSettings_ParallaxAndApproachRateOverride_ClampAndPersistViaJson()
    {
        var s = new UserSettings();
        Assert.Equal(1.0f, s.ParallaxIntensity, 3);
        Assert.Equal(0.0f, s.ApproachRateOverride, 3);
        Assert.Equal(8.2f, s.ResolveEffectiveAr(8.2f), 3);

        // Clamp out-of-range values safely
        s.ParallaxIntensity = 5.0f;
        Assert.Equal(2.0f, s.ParallaxIntensity, 3);
        s.ParallaxIntensity = -2.0f;
        Assert.Equal(0.0f, s.ParallaxIntensity, 3);
        s.ParallaxIntensity = 1.45f;

        s.ApproachRateOverride = 12.5f;
        Assert.Equal(10.0f, s.ApproachRateOverride, 3);
        s.ApproachRateOverride = 2.0f;
        Assert.Equal(4.0f, s.ApproachRateOverride, 3);
        s.ApproachRateOverride = 9.2f;
        Assert.Equal(9.2f, s.ResolveEffectiveAr(6.0f), 3);

        string json = s.ToJson();
        UserSettings parsed = UserSettings.FromJson(json);
        Assert.Equal(1.45f, parsed.ParallaxIntensity, 3);
        Assert.Equal(9.2f, parsed.ApproachRateOverride, 3);
        Assert.Equal(9.2f, parsed.ResolveEffectiveAr(5.5f), 3);

        // 0.0 resets back to Auto (native beatmap AR)
        parsed.ApproachRateOverride = 0.0f;
        Assert.Equal(0.0f, parsed.ApproachRateOverride, 3);
        Assert.Equal(5.5f, parsed.ResolveEffectiveAr(5.5f), 3);
    }

    [Fact]
    public void AppVersionInfo_DetectsNewerGitHubReleasesAndExtractsExeAssetUrl()
    {
        Assert.True(AppVersionInfo.IsNewerVersion("v1.4.0", "1.3.0"));
        Assert.True(AppVersionInfo.IsNewerVersion("2.0.0", "1.3.0"));
        Assert.False(AppVersionInfo.IsNewerVersion("v1.3.0", "1.3.0"));
        Assert.False(AppVersionInfo.IsNewerVersion("v1.2.0", "1.3.0"));

        const string sampleJson = """
        {
          "tag_name": "v1.4.0",
          "html_url": "https://github.com/Shulops/osu-da-shopee/releases/tag/v1.4.0",
          "assets": [
            {
              "name": "OsuDaShopee.exe",
              "browser_download_url": "https://github.com/Shulops/osu-da-shopee/releases/download/v1.4.0/OsuDaShopee.exe"
            }
          ]
        }
        """;

        UpdateAvailableInfo? update = AppVersionInfo.ParseLatestReleaseJson(sampleJson, "1.3.0");
        Assert.NotNull(update);
        Assert.Equal("v1.4.0", update!.LatestTag);
        Assert.Equal("https://github.com/Shulops/osu-da-shopee/releases/download/v1.4.0/OsuDaShopee.exe", update.DownloadUrl);

        // Same or older version returns null
        Assert.Null(AppVersionInfo.ParseLatestReleaseJson(sampleJson, "1.4.0"));
    }
}
