using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;
using OsuDaShopee.Core.Storage;

namespace OsuDaShopee.Core.Tests;

public class OsuBeatmapParserTests
{
    private const string SampleOsuV14 = """
        osu file format v14

        [General]
        AudioFilename: track.mp3
        AudioLeadIn: 0
        PreviewTime: 12345
        Mode: 0

        [Metadata]
        Title:Test Song
        TitleUnicode:Teste Música
        Artist:Test Artist
        ArtistUnicode:Artista Teste
        Creator:MapperPro
        Version:Insane
        BeatmapID:987654

        [Difficulty]
        HPDrainRate:6
        CircleSize:4.2
        OverallDifficulty:8
        ApproachRate:9.2
        SliderMultiplier:1.6
        SliderTickRate:2

        [Events]
        //Background and Video events
        0,0,"bg.jpg",0,0

        [TimingPoints]
        1000,400,4,1,0,100,1,0
        2600,-50,4,1,0,100,0,0
        5000,-200,4,1,0,100,0,0

        [HitObjects]
        100,100,1000,5,0,0:0:0:0:
        200,120,1400,1,8,0:0:0:0:
        150,200,1800,2,0,L|310:200,1,160
        120,180,2600,6,0,P|200:100|280:180,2,320,2|8|4,0:0|0:0|0:0,0:0:0:0:
        300,260,5000,2,0,B|350:200|350:200|420:260,1,160
        256,192,7000,12,4,9000,0:0:0:0:
        """;

    [Fact]
    public void Parse_V14StandardMap_ExtractsMetadataTimingPointsAndAllHitObjectTypes()
    {
        ParsedOsuBeatmap parsed = OsuBeatmapParser.Parse(SampleOsuV14);

        Assert.Equal(0, parsed.Mode);
        Assert.Equal("track.mp3", parsed.AudioFilename);
        Assert.Equal("bg.jpg", parsed.BackgroundFilename);
        Assert.Equal(12345.0, parsed.PreviewTimeMs);
        Assert.Equal("Teste Música", parsed.Title);
        Assert.Equal("Artista Teste", parsed.Artist);
        Assert.Equal("MapperPro", parsed.Creator);
        Assert.Equal("Insane", parsed.Version);

        Beatmap bm = parsed.Beatmap;
        Assert.True(bm.IsImportedOsu);
        Assert.Equal("Insane", bm.DisplayDifficultyName);
        Assert.Equal(4.2f, bm.Cs, precision: 2);
        Assert.Equal(9.2f, bm.Ar, precision: 2);
        Assert.Equal(8.0f, bm.Od, precision: 2);
        Assert.Equal(6.0f, bm.Hp, precision: 2);
        Assert.Equal(1.6f, bm.SliderVelocity, precision: 2);
        Assert.True(bm.StarRating > 0.0);

        // Only uninherited red timing points belong in Beatmap.TimingPoints
        Assert.Single(bm.TimingPoints);
        Assert.Equal(1000.0, bm.TimingPoints[0].StartTimeMs, precision: 2);
        Assert.Equal(150.0, bm.TimingPoints[0].Bpm, precision: 2);

        // 6 objects: 2 circles, 3 sliders (L, P, B), 1 spinner
        Assert.Equal(6, bm.Objects.Count);

        var c1 = Assert.IsType<HitCircle>(bm.Objects[0]);
        Assert.Equal(1000.0, c1.StartTimeMs);
        Assert.True(c1.NewCombo);
        Assert.Equal(1, c1.ComboNumber);

        var c2 = Assert.IsType<HitCircle>(bm.Objects[1]);
        Assert.Equal(1400.0, c2.StartTimeMs);
        Assert.False(c2.NewCombo);
        Assert.Equal(2, c2.ComboNumber);
        Assert.True(c2.HitSound.HasFlag(HitSoundFlags.Clap));

        // Linear slider at 1800ms: SV=1.6, beat=400ms, len=160 -> dur = (160/(160))*400 = 400ms -> end=2200ms
        var sLin = Assert.IsType<Slider>(bm.Objects[2]);
        Assert.Equal(SliderCurveType.Linear, sLin.CurveType);
        Assert.Equal(1800.0, sLin.StartTimeMs, precision: 2);
        Assert.Equal(2200.0, sLin.EndTimeMs, precision: 2);
        Assert.Equal(1, sLin.Repeats);
        Assert.Single(sLin.TickTimesMs); // SliderTickRate=2 over 1 beat -> 1 midpoint tick at +200ms

        // PerfectCircle slider at 2600ms with inherited green -50 (2.0x SV -> effSv=3.2):
        // spanDur = (320 / 320) * 400 = 400ms, 2 repeats -> total 800ms -> end=3400ms
        var sPerf = Assert.IsType<Slider>(bm.Objects[3]);
        Assert.Equal(SliderCurveType.PerfectCircle, sPerf.CurveType);
        Assert.Equal(2, sPerf.Repeats);
        Assert.Equal(2600.0, sPerf.StartTimeMs, precision: 2);
        Assert.Equal(3400.0, sPerf.EndTimeMs, precision: 2);
        Assert.Equal(3, sPerf.EdgeHitSounds.Count);
        Assert.True(sPerf.EdgeHitSounds[0].HasFlag(HitSoundFlags.Whistle));
        Assert.True(sPerf.EdgeHitSounds[1].HasFlag(HitSoundFlags.Clap));
        Assert.True(sPerf.EdgeHitSounds[2].HasFlag(HitSoundFlags.Finish));

        // Bezier slider at 5000ms with inherited green -200 (0.5x SV -> effSv=0.8):
        // spanDur = (160 / 80) * 400 = 800ms -> end=5800ms
        var sBez = Assert.IsType<Slider>(bm.Objects[4]);
        Assert.Equal(SliderCurveType.Bezier, sBez.CurveType);
        Assert.Equal(5000.0, sBez.StartTimeMs, precision: 2);
        Assert.Equal(5800.0, sBez.EndTimeMs, precision: 2);

        var sp = Assert.IsType<Spinner>(bm.Objects[5]);
        Assert.Equal(7000.0, sp.StartTimeMs);
        Assert.Equal(9000.0, sp.EndTimeMs);
    }

    [Fact]
    public void Parse_NonStandardMode_ReportsModeCorrectly()
    {
        string maniaMap = SampleOsuV14.Replace("Mode: 0", "Mode: 3");
        ParsedOsuBeatmap parsed = OsuBeatmapParser.Parse(maniaMap);
        Assert.Equal(3, parsed.Mode);
    }

    [Fact]
    public void SliderCurve_PerfectCircle_FollowsTrueCircularArcAndCollinearFallback()
    {
        // Semicircle centered at (200, 200) with radius 100: (100,200) -> (200,100) -> (300,200)
        // Arc length = pi * 100 ~= 314.159
        var arcPoints = new List<Vector2>
        {
            new(100f, 200f),
            new(200f, 100f),
            new(300f, 200f)
        };
        var curve = SliderCurve.Build(SliderCurveType.PerfectCircle, arcPoints, MathF.PI * 100f);

        Vector2 start = curve.PositionAtProgress(0.0);
        Vector2 mid = curve.PositionAtProgress(0.5);
        Vector2 end = curve.PositionAtProgress(1.0);

        Assert.InRange(Vector2.Distance(start, new Vector2(100f, 200f)), 0f, 1.5f);
        Assert.InRange(Vector2.Distance(mid, new Vector2(200f, 100f)), 0f, 1.5f);
        Assert.InRange(Vector2.Distance(end, new Vector2(300f, 200f)), 0f, 1.5f);

        // Every sampled point along the arc must lie at radius ~100 from center (200, 200)
        var center = new Vector2(200f, 200f);
        for (double t = 0.0; t <= 1.0; t += 0.1)
        {
            float dist = Vector2.Distance(curve.PositionAtProgress(t), center);
            Assert.InRange(dist, 98.5f, 101.5f);
        }

        // Collinear points must safely fall back to linear/Bezier with finite coordinates
        var collinear = new List<Vector2> { new(100f, 100f), new(200f, 100f), new(300f, 100f) };
        var fallbackCurve = SliderCurve.Build(SliderCurveType.PerfectCircle, collinear, 200.0);
        Vector2 fbMid = fallbackCurve.PositionAtProgress(0.5);
        Assert.True(float.IsFinite(fbMid.X) && float.IsFinite(fbMid.Y));
        Assert.InRange(fbMid.X, 198f, 202f);
        Assert.InRange(fbMid.Y, 98f, 102f);
    }

    [Fact]
    public void LibraryStore_SaveImportedOszAndBestScoreById_RoundTripsCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ods-lib-osz-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var store = new LibraryStore(tempRoot);

            var meta = new BeatmapSetMetadata
            {
                Title = "Imported Pack",
                Artist = "osu! Mapper",
                DurationMs = 90000.0,
                MinBpm = 160.0,
                MaxBpm = 160.0,
                IsImportedOsu = true,
                GeneratorVersion = 2
            };

            var diffs = new List<Beatmap>
            {
                new() { Id = "diff-easy", Difficulty = DifficultyPreset.Easy, DifficultyName = "Easy", IsImportedOsu = true, StarRating = 1.8 },
                new() { Id = "diff-normal", Difficulty = DifficultyPreset.Normal, DifficultyName = "Normal", IsImportedOsu = true, StarRating = 2.9 },
                new() { Id = "diff-insane", Difficulty = DifficultyPreset.Hard, DifficultyName = "Insane", IsImportedOsu = true, StarRating = 4.7 },
                new() { Id = "diff-extra", Difficulty = DifficultyPreset.Hard, DifficultyName = "Extra", IsImportedOsu = true, StarRating = 6.1 }
            };

            byte[] dummyAudio = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00];
            LibrarySongEntry saved = store.SaveImportedOsz(dummyAudio, ".wav", meta, null, diffs);

            Assert.True(saved.Metadata.IsImportedOsu);
            Assert.True(File.Exists(saved.AudioFilePath));
            Assert.EndsWith(".wav", saved.AudioFilePath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(4, saved.GetOrderedBeatmaps().Count);

            var score = new PlayScoreRecord
            {
                BeatmapId = "diff-extra",
                Difficulty = DifficultyPreset.Hard,
                Score = 420000,
                Accuracy = 0.984,
                MaxCombo = 310,
                Grade = Grade.S,
                Count300 = 200,
                Count100 = 5,
                Count50 = 0,
                CountMiss = 0,
                PlayedAtUtc = DateTime.UtcNow
            };
            store.SaveBestScoreById(saved, saved.GetOrderedBeatmaps()[3], score);

            // Reload fresh from disk
            List<LibrarySongEntry> loaded = store.LoadAllSongs();
            LibrarySongEntry reloaded = Assert.Single(loaded);
            Assert.True(reloaded.Metadata.IsImportedOsu);
            Assert.Equal(4, reloaded.GetOrderedBeatmaps().Count);
            Assert.Equal("Extra", reloaded.GetOrderedBeatmaps()[3].DisplayDifficultyName);

            PlayScoreRecord? best = reloaded.GetBestScore(reloaded.GetOrderedBeatmaps()[3]);
            Assert.NotNull(best);
            Assert.Equal(420000L, best!.Score);
            Assert.Equal(Grade.S, best.Grade);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
