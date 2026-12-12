using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;

namespace OsuDaShopee.Core.Tests;

public class GameplayRulesetTests
{
    [Fact]
    public void DifficultyMetrics_ExactOsuFormulas()
    {
        Assert.Equal(36.48f, DifficultyMetrics.CircleRadiusOsuPx(4f), precision: 3);

        Assert.Equal(1200.0, DifficultyMetrics.PreemptMs(5f), precision: 3);
        Assert.Equal(800.0, DifficultyMetrics.FadeInMs(5f), precision: 3);

        Assert.Equal(600.0, DifficultyMetrics.PreemptMs(9f), precision: 3);
        Assert.Equal(400.0, DifficultyMetrics.FadeInMs(9f), precision: 3);

        Assert.Equal(1440.0, DifficultyMetrics.PreemptMs(3f), precision: 3);
        Assert.Equal(960.0, DifficultyMetrics.FadeInMs(3f), precision: 3);

        var (w300, w100, w50, miss) = DifficultyMetrics.HitWindowsMs(8f);
        Assert.Equal(32.0, w300, precision: 3);
        Assert.Equal(76.0, w100, precision: 3);
        Assert.Equal(120.0, w50, precision: 3);
        Assert.Equal(400.0, miss, precision: 3);

        Assert.Equal(2, DifficultyMetrics.DifficultyMultiplier(3f, 4f, 3f));
        Assert.Equal(3, DifficultyMetrics.DifficultyMultiplier(4f, 6.5f, 5f));
        Assert.Equal(4, DifficultyMetrics.DifficultyMultiplier(6f, 9f, 8f));
    }

    [Fact]
    public void SpatialNotelockAndEarlyClick_ShakesWithoutMiss_AllowsHittingUnderCursor()
    {
        var map = new Beatmap
        {
            Id = "notelock-test",
            Cs = 4f,
            Od = 0f, // window50 = 200ms so circle 1 is still unhit/active at t=1200
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new HitCircle { StartTimeMs = 1000, Position = new Vector2(100f, 100f), HitSound = HitSoundFlags.Normal },
                new HitCircle { StartTimeMs = 1200, Position = new Vector2(300f, 200f), HitSound = HitSoundFlags.Clap }
            ]
        };

        var session = new GameplaySession(map);
        var events = new List<HitEvent>();

        // Click Circle 1 early at t=700 (delta = -300ms inside [-400, -200))
        session.Update(700.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        Assert.Single(events);
        Assert.True(events[0].IsShake);
        Assert.Equal(HitJudgment.None, events[0].Judgment);
        Assert.Equal(0, session.CountMiss);
        Assert.True(session.ObjectStates[0].LastShakeTimeMs >= 700.0);
        Assert.False(session.ObjectStates[0].IsCompleted);

        // Click Circle 2 at t=1200 while Circle 1 is still unhit elsewhere (delta1=+200 <= w50)
        session.Update(1200.0, new GameplayInputState(new Vector2(300f, 200f), 1, true), events);
        Assert.Equal(0, session.CountMiss);
        Assert.False(session.ObjectStates[0].IsCompleted);
        Assert.True(session.ObjectStates[1].IsCompleted);
        Assert.Equal(HitJudgment.Hit300, session.ObjectStates[1].FinalJudgment);
        Assert.Equal(1, session.Count300);
        Assert.Contains(events, e => e.Judgment == HitJudgment.Hit300 && e.Position == new Vector2(300f, 200f));
    }

    [Fact]
    public void Slider_ClassicRules_BinaryHead_36msTailLeniency_MissedTailNoComboBreak()
    {
        var (_, _, w50, _) = DifficultyMetrics.HitWindowsMs(8f); // 120ms

        // Subcase A: late head hit (+0.9 * w50), tick tracked, early release 30ms before end -> Hit300, single Acc denominator
        var mapA = CreateLinearSliderBeatmap(od: 8f, cs: 4f, hp: 5f);
        var sessionA = new GameplaySession(mapA);
        var eventsA = new List<HitEvent>();

        double headHitTime = 1000.0 + 0.9 * w50; // 1108ms
        sessionA.Update(headHitTime, new GameplayInputState(new Vector2(100f, 100f), 1, true), eventsA);
        Assert.True(sessionA.ObjectStates[0].IsHeadHit);
        Assert.Equal(30L, sessionA.Score);
        Assert.Equal(1, sessionA.Combo);
        Assert.Equal(0, sessionA.Count300);

        // Track tick at 1250ms (ball midpoint at 150, 100)
        sessionA.Update(1250.0, new GameplayInputState(new Vector2(150f, 100f), 0, true), eventsA);
        Assert.Equal(40L, sessionA.Score);
        Assert.Equal(2, sessionA.Combo);
        Assert.Contains(eventsA, e => e.IsSliderTick && !e.IsComboBreak);

        // Hold inside [EndTimeMs - 36, EndTimeMs] at 1468ms (32ms before 1500ms)
        sessionA.Update(1468.0, new GameplayInputState(new Vector2(193.6f, 100f), 0, true), eventsA);
        // Release 30ms before endTime (1470ms)
        sessionA.Update(1470.0, new GameplayInputState(new Vector2(194f, 100f), 0, false), eventsA);
        // Reach endTime (1500ms) without holding
        sessionA.Update(1500.0, new GameplayInputState(new Vector2(200f, 100f), 0, false), eventsA);

        Assert.True(sessionA.ObjectStates[0].IsCompleted);
        Assert.Equal(HitJudgment.Hit300, sessionA.ObjectStates[0].FinalJudgment);
        Assert.Equal(1, sessionA.Count300);
        Assert.Equal(0, sessionA.Count100);
        Assert.Equal(0, sessionA.Count50);
        Assert.Equal(0, sessionA.CountMiss);
        Assert.Equal(100.0, sessionA.Accuracy, precision: 6);
        Assert.Equal(3, sessionA.Combo);

        // Subcase B: missing ONLY the tail (release 100ms before endTime) -> Hit100, NO combo break
        var mapB = CreateLinearSliderBeatmap(od: 8f, cs: 4f, hp: 5f);
        var sessionB = new GameplaySession(mapB);
        var eventsB = new List<HitEvent>();

        sessionB.Update(1000.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), eventsB);
        sessionB.Update(1250.0, new GameplayInputState(new Vector2(150f, 100f), 0, true), eventsB);
        // Release at 1400ms (100ms before 1500ms) and stay unheld through tail window
        sessionB.Update(1400.0, new GameplayInputState(new Vector2(180f, 100f), 0, false), eventsB);
        sessionB.Update(1470.0, new GameplayInputState(new Vector2(194f, 100f), 0, false), eventsB);
        sessionB.Update(1500.0, new GameplayInputState(new Vector2(200f, 100f), 0, false), eventsB);

        Assert.True(sessionB.ObjectStates[0].IsCompleted);
        Assert.Equal(HitJudgment.Hit100, sessionB.ObjectStates[0].FinalJudgment);
        Assert.Equal(0, sessionB.Count300);
        Assert.Equal(1, sessionB.Count100);
        Assert.Equal(0, sessionB.CountMiss);
        Assert.Equal(2, sessionB.Combo);
        Assert.DoesNotContain(eventsB, e => e.IsComboBreak);
    }

    [Fact]
    public void Slider_DualKeyAlternatingHold_NeverBreaksTracking()
    {
        var map = CreateLinearSliderBeatmap(od: 8f, cs: 4f, hp: 5f);
        var session = new GameplaySession(map);
        var events = new List<HitEvent>();
        bool anyBreak = false;

        // K1 pressed at head
        session.Update(1000.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        anyBreak |= events.Exists(e => e.IsComboBreak);

        // K2 pressed while K1 still held
        session.Update(1150.0, new GameplayInputState(new Vector2(130f, 100f), 1, true), events);
        anyBreak |= events.Exists(e => e.IsComboBreak);

        // K1 released while K2 remains held across tick
        session.Update(1250.0, new GameplayInputState(new Vector2(150f, 100f), 0, true), events);
        anyBreak |= events.Exists(e => e.IsComboBreak);

        // K2 remains held through tail
        session.Update(1500.0, new GameplayInputState(new Vector2(200f, 100f), 0, true), events);
        anyBreak |= events.Exists(e => e.IsComboBreak);

        Assert.False(anyBreak);
        Assert.Equal(HitJudgment.Hit300, session.ObjectStates[0].FinalJudgment);
        Assert.Equal(1, session.Count300);
        Assert.Equal(3, session.Combo);
    }

    [Fact]
    public void Spinner_WrapAroundAndDeadzone_Scores300AndBonus()
    {
        var map = new Beatmap
        {
            Id = "spinner-test",
            Cs = 4f,
            Od = 4f, // 2.6 + 0.35*4 = 4.0 rot/sec => 4.0 rotations required in 1s
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new Spinner
                {
                    StartTimeMs = 1000,
                    EndTimeMs = 2000,
                    Position = new Vector2(256f, 192f),
                    HitSound = HitSoundFlags.Finish
                }
            ]
        };

        var session = new GameplaySession(map);
        var events = new List<HitEvent>();
        var center = new Vector2(256f, 192f);

        // Phase 1: jitter inside < 8px deadzone from t=1000..1100 must yield zero rotation
        for (int i = 0; i <= 10; i++)
        {
            double t = 1000.0 + i * 10.0;
            double angle = i * 0.8;
            var jitterPos = center + new Vector2((float)(5.0 * System.Math.Cos(angle)), (float)(5.0 * System.Math.Sin(angle)));
            session.Update(t, new GameplayInputState(jitterPos, 0, true), events);
        }

        Assert.Equal(0.0, session.ObjectStates[0].SpinnerTotalAngleRad, precision: 6);
        Assert.Equal(0.0, session.ObjectStates[0].SpinnerProgress01, precision: 6);

        // Phase 2: clean 6 full rotations at radius 80px from t=1100..2000 (crosses +pi/-pi 6 times)
        int bonusEventCount = 0;
        const int steps = 180;
        for (int i = 0; i <= steps; i++)
        {
            double t = 1100.0 + 900.0 * i / steps;
            double angle = 0.2 + (6.0 * 2.0 * System.Math.PI) * i / steps;
            var pos = center + new Vector2((float)(80.0 * System.Math.Cos(angle)), (float)(80.0 * System.Math.Sin(angle)));
            session.Update(t, new GameplayInputState(pos, 0, true), events);
            bonusEventCount += events.Count(e => e.IsSpinnerBonus);
        }

        Assert.True(session.ObjectStates[0].IsCompleted);
        Assert.Equal(HitJudgment.Hit300, session.ObjectStates[0].FinalJudgment);
        Assert.Equal(1, session.Count300);
        Assert.Equal(2, session.ObjectStates[0].SpinnerBonusSpins);
        Assert.Equal(2, bonusEventCount);
        Assert.True(session.Score >= 6 * 100L + 2 * 1000L + 300L);
    }

    [Fact]
    public void HpCalibration_SparseBalladAll300_NeverDropsBelow25Percent()
    {
        var objects = new List<HitObject>();
        double t = 1000.0;
        for (int i = 0; i < 25; i++)
        {
            objects.Add(new HitCircle
            {
                StartTimeMs = t,
                Position = new Vector2(150f + (i % 4) * 60f, 192f),
                NewCombo = i % 4 == 0,
                ComboNumber = (i % 4) + 1,
                HitSound = HitSoundFlags.Normal
            });
            t += 1800.0; // < 2000ms so drain stays continuously active
        }

        double spinnerStart = t; // 1800ms after last circle (< 2000ms gap)
        double spinnerEnd = spinnerStart + 4000.0;
        objects.Add(new Spinner
        {
            StartTimeMs = spinnerStart,
            EndTimeMs = spinnerEnd,
            Position = new Vector2(256f, 192f),
            NewCombo = true,
            ComboNumber = 1,
            HitSound = HitSoundFlags.Finish
        });

        var map = new Beatmap
        {
            Id = "sparse-ballad-hard",
            Difficulty = DifficultyPreset.Hard,
            Ar = 9.0f,
            Cs = 4.5f,
            Od = 8.0f,
            Hp = 6.5f,
            Objects = objects
        };

        float calibrated = HpSystem.CalibrateDrainMultiplier(map);
        Assert.InRange(calibrated, 0.05f, 0.999f);
        map.HpDrainMultiplier = calibrated;

        var session = new GameplaySession(map, noFail: false);
        var events = new List<HitEvent>();
        double minHp = session.CurrentHp;

        int nextCircleIdx = 0;
        var center = new Vector2(256f, 192f);
        double spinAngle = 0.0;

        for (double cur = 0.0; cur <= spinnerEnd + 100.0; cur += 10.0)
        {
            Vector2 cursor = center;
            int press = 0;
            bool hold = false;

            if (nextCircleIdx < 25 && System.Math.Abs(cur - objects[nextCircleIdx].StartTimeMs) < 1e-6)
            {
                cursor = objects[nextCircleIdx].Position;
                press = 1;
                hold = true;
                nextCircleIdx++;
            }
            else if (cur >= spinnerStart && cur <= spinnerEnd)
            {
                spinAngle += 0.35; // > 5.5 rot/sec at 10ms steps
                cursor = center + new Vector2((float)(70.0 * System.Math.Cos(spinAngle)), (float)(70.0 * System.Math.Sin(spinAngle)));
                hold = true;
            }

            session.Update(cur, new GameplayInputState(cursor, press, hold), events);
            if (session.CurrentHp < minHp)
                minHp = session.CurrentHp;
        }

        Assert.False(session.IsFailed);
        Assert.True(session.IsFinished);
        Assert.Equal(26, session.Count300);
        Assert.True(minHp >= 24.5, $"Expected minHp >= 24.5, got {minHp:F2}");
    }

    [Fact]
    public void GradeCalculator_ClassicThresholds()
    {
        Assert.Equal(100.0, GradeCalculator.ComputeAccuracy(0, 0, 0, 0), precision: 6);
        Assert.Equal(83.333333, GradeCalculator.ComputeAccuracy(3, 1, 0, 0), precision: 4);

        Assert.Equal(Grade.SS, GradeCalculator.ComputeGrade(0, 0, 0, 0));
        Assert.Equal(Grade.SS, GradeCalculator.ComputeGrade(100, 0, 0, 0));
        Assert.Equal(Grade.S, GradeCalculator.ComputeGrade(91, 9, 0, 0));
        Assert.Equal(Grade.S, GradeCalculator.ComputeGrade(91, 8, 1, 0));
        Assert.Equal(Grade.A, GradeCalculator.ComputeGrade(91, 7, 2, 0)); // >1% 50s drops S -> A
        Assert.Equal(Grade.A, GradeCalculator.ComputeGrade(91, 0, 0, 9)); // >90% 300s with miss -> A
        Assert.Equal(Grade.A, GradeCalculator.ComputeGrade(81, 19, 0, 0));
        Assert.Equal(Grade.B, GradeCalculator.ComputeGrade(81, 10, 0, 9)); // >80% 300s with miss -> B
        Assert.Equal(Grade.B, GradeCalculator.ComputeGrade(71, 29, 0, 0));
        Assert.Equal(Grade.C, GradeCalculator.ComputeGrade(71, 0, 0, 29)); // >60% 300s -> C
        Assert.Equal(Grade.C, GradeCalculator.ComputeGrade(61, 0, 0, 39));
        Assert.Equal(Grade.D, GradeCalculator.ComputeGrade(60, 40, 0, 0)); // exactly 60% -> D
    }

    [Fact]
    public void ModHelper_PreparePlayableBeatmap_AppliesHardRockFlipScalingAndStacking()
    {
        var baseMap = new Beatmap
        {
            Id = "mod-test",
            Cs = 4.0f,
            Ar = 7.0f,
            Od = 6.0f,
            Hp = 5.0f,
            StarRating = 4.5,
            Objects =
            [
                new HitCircle { StartTimeMs = 1000, Position = new Vector2(200f, 100f) },
                new HitCircle { StartTimeMs = 1150, Position = new Vector2(200f, 100f) }
            ]
        };

        Beatmap hrMap = ModHelper.PreparePlayableBeatmap(baseMap, GameplayMods.HardRock);
        Assert.Equal(5.2f, hrMap.Cs, 2);
        Assert.Equal(9.8f, hrMap.Ar, 2);
        Assert.Equal(8.4f, hrMap.Od, 2);
        Assert.Equal(7.0f, hrMap.Hp, 2);

        // Y is vertically flipped (384 - 100 = 284) and the first note is stacked diagonally
        Assert.Equal(284f, hrMap.Objects[1].Position.Y, 2);
        Assert.True(hrMap.Objects[0].Position.X < hrMap.Objects[1].Position.X);
        Assert.True(hrMap.Objects[0].Position.Y < hrMap.Objects[1].Position.Y);

        // Original map remains untouched
        Assert.Equal(100f, baseMap.Objects[0].Position.Y, 2);
        Assert.Equal(GameplayMods.HardRock, ModHelper.Toggle(GameplayMods.Easy, GameplayMods.HardRock));
        Assert.Equal(GameplayMods.Easy, ModHelper.Toggle(GameplayMods.HardRock, GameplayMods.Easy));
    }

    [Fact]
    public void GameplaySession_EasyMod_GrantsThreeLivesBeforeFail()
    {
        var objects = new List<HitObject>();
        for (int i = 0; i < 40; i++)
            objects.Add(new HitCircle { StartTimeMs = 1000 + i * 250, Position = new Vector2(200f, 200f) });

        var map = new Beatmap
        {
            Id = "ez-lives",
            Cs = 4f,
            Ar = 8f,
            Od = 7f,
            Hp = 9f,
            HpDrainMultiplier = 1f,
            Objects = objects
        };

        var session = new GameplaySession(map, noFail: false, playbackRate: 1.0, mods: GameplayMods.Easy);
        Assert.Equal(2, session.RemainingExtraLives);

        var events = new List<HitEvent>();
        bool revivedAtLeastOnce = false;
        for (double t = 0; t <= 12000; t += 50)
        {
            session.Update(t, new GameplayInputState(Vector2.Zero, 0, false), events);
            if (session.RemainingExtraLives < 2 && !session.IsFailed)
                revivedAtLeastOnce = true;
            if (session.IsFailed)
                break;
        }

        Assert.True(revivedAtLeastOnce, "Easy mod should revive the player at least once before failing.");
        Assert.Equal(0, session.RemainingExtraLives);
    }

    [Fact]
    public void PerformanceCalculator_AndReplayRoundTrip_WorkDeterministically()
    {
        double ppSs = PerformanceCalculator.ComputePp(5.0, 8.0f, 100.0, 200, 200, 0, GameplayMods.None, 1.0);
        double ppHdHr = PerformanceCalculator.ComputePp(5.5, 9.5f, 100.0, 200, 200, 0, GameplayMods.Hidden | GameplayMods.HardRock, 1.5);
        double ppUnranked = PerformanceCalculator.ComputePp(5.0, 8.0f, 100.0, 200, 200, 0, GameplayMods.Relax, 1.0);
        Assert.True(ppSs > 50.0);
        Assert.True(ppHdHr > ppSs);
        Assert.Equal(0.0, ppUnranked);

        var rec = new ReplayRecorder();
        rec.Record(100.0, new Vector2(100f, 100f), true, false, false, false);
        rec.Record(200.0, new Vector2(200f, 150f), false, true, false, false);
        ReplayData data = rec.BuildReplay("map-1", "song-1", GameplayMods.Hidden, false, 1.25f, new PlayScoreRecord { Score = 50000, Accuracy = 99.5, Pp = ppSs, Grade = Grade.S });

        var player = new ReplayPlayer(data);
        GameplayInputState s1 = player.Sample(100.0);
        Assert.Equal(1, s1.PressEventsThisFrame);
        Assert.True(s1.AnyHoldActive);
        GameplayInputState sMid = player.Sample(150.0);
        Assert.InRange(sMid.CursorPlayfieldPos.X, 149f, 151f);
        GameplayInputState s2 = player.Sample(200.0);
        Assert.Equal(1, s2.PressEventsThisFrame);
    }

    [Fact]
    public void HpSystem_PausesDuringLeadInBreaksAndSpinners_AndNoFailPreventsFail()
    {
        var map = new Beatmap
        {
            Id = "pause-drain-test",
            Cs = 4f,
            Od = 5f,
            Ar = 9f,
            Hp = 8f,
            HpDrainMultiplier = 1f,
            Objects =
            [
                new HitCircle { StartTimeMs = 2000, Position = new Vector2(100f, 100f) },
                new HitCircle { StartTimeMs = 5000, Position = new Vector2(200f, 100f) }, // 3000ms break >= 2000ms
                new Spinner { StartTimeMs = 6000, EndTimeMs = 9000, Position = new Vector2(256f, 192f) }
            ]
        };

        var session = new GameplaySession(map, noFail: true);
        var events = new List<HitEvent>();

        // Lead-in: t=0..2000 must not drain HP
        session.Update(0.0, new GameplayInputState(Vector2.Zero, 0, false), events);
        session.Update(2000.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        Assert.Equal(100.0, session.CurrentHp, precision: 5);

        // Break [2000..5000] (>= 2000ms) must not drain HP
        session.Update(5000.0, new GameplayInputState(new Vector2(200f, 100f), 1, true), events);
        Assert.Equal(100.0, session.CurrentHp, precision: 5);

        // Active drain between 5000..6000 (1s), then paused during spinner 6000..9000
        session.Update(6000.0, new GameplayInputState(Vector2.Zero, 0, false), events);
        double hpAtSpinnerStart = session.CurrentHp;
        Assert.True(hpAtSpinnerStart < 100.0);

        session.Update(8900.0, new GameplayInputState(Vector2.Zero, 0, false), events);
        Assert.Equal(hpAtSpinnerStart, session.CurrentHp, precision: 5);
        Assert.False(session.IsFailed);

        // Miss spinner at 9000 under NoFail -> drops HP sharply without failing
        session.Update(9000.0, new GameplayInputState(Vector2.Zero, 0, false), events);
        Assert.False(session.IsFailed);
    }

    [Fact]
    public void GameplaySession_BuildScoreRecord_PreservesStatsAndSignedMeanHitError()
    {
        var map = new Beatmap
        {
            Id = "song-xyz-normal",
            Difficulty = DifficultyPreset.Normal,
            Cs = 4f,
            Od = 5f,
            Ar = 7.5f,
            Hp = 5f,
            Objects =
            [
                new HitCircle { StartTimeMs = 1000, Position = new Vector2(100f, 100f) },
                new HitCircle { StartTimeMs = 2000, Position = new Vector2(200f, 100f) }
            ]
        };

        var session = new GameplaySession(map);
        var events = new List<HitEvent>();

        session.Update(990.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);  // -10ms
        session.Update(2030.0, new GameplayInputState(new Vector2(200f, 100f), 1, true), events); // +30ms

        PlayScoreRecord record = session.BuildScoreRecord();
        Assert.Equal("song-xyz-normal", record.BeatmapId);
        Assert.Equal(DifficultyPreset.Normal, record.Difficulty);
        Assert.Equal(2, record.Count300);
        Assert.Equal(0, record.CountMiss);
        Assert.Equal(2, record.MaxCombo);
        Assert.Equal(Grade.SS, record.Grade);
        Assert.Equal(100.0, record.Accuracy, precision: 6);
        Assert.Equal(10.0, record.MeanHitErrorMs, precision: 4);
    }

    [Fact]
    public void StackedCircles_SpatialNotelockHitsEarliestObjectFirst()
    {
        var map = new Beatmap
        {
            Id = "stacked-notelock",
            Cs = 4f,
            Od = 5f, // w50 = 150
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new HitCircle { StartTimeMs = 1000, Position = new Vector2(200f, 200f) },
                new HitCircle { StartTimeMs = 1080, Position = new Vector2(200f, 200f) }
            ]
        };

        var session = new GameplaySession(map);
        var events = new List<HitEvent>();

        session.Update(1070.0, new GameplayInputState(new Vector2(200f, 200f), 1, true), events);

        Assert.True(session.ObjectStates[0].IsCompleted);
        Assert.False(session.ObjectStates[1].IsCompleted);
        Assert.Equal(HitJudgment.Hit100, session.ObjectStates[0].FinalJudgment); // delta=+70 -> w300=50 < 70 <= w100=100
    }

    [Fact]
    public void Slider_WithRepeat_ScoresPingPongEdgeAndBreaksComboOnMissedTick()
    {
        var map = new Beatmap
        {
            Id = "repeat-slider",
            Cs = 4f,
            Od = 8f,
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new Slider
                {
                    StartTimeMs = 1000,
                    EndTimeMs = 2000,
                    Position = new Vector2(100f, 100f),
                    CurveType = SliderCurveType.Linear,
                    ControlPoints = [new Vector2(100f, 100f), new Vector2(300f, 100f)],
                    Repeats = 2,
                    PixelLength = 200.0,
                    TickTimesMs = [1250.0, 1750.0],
                    EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Clap, HitSoundFlags.Whistle],
                    HitSound = HitSoundFlags.Normal
                }
            ]
        };

        // Full combo repeat slider (head + 2 ticks + 1 repeat + tail = 5 checkpoints)
        var sessionFull = new GameplaySession(map);
        var events = new List<HitEvent>();

        sessionFull.Update(1000.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        sessionFull.Update(1250.0, new GameplayInputState(new Vector2(200f, 100f), 0, true), events);
        Assert.Equal(0.5, sessionFull.ObjectStates[0].SliderProgress01, precision: 3);

        // Repeat turnaround at 1500ms is at (300, 100)
        sessionFull.Update(1500.0, new GameplayInputState(new Vector2(300f, 100f), 0, true), events);
        Assert.Contains(events, e => e.IsSliderEdge && e.Sound == HitSoundFlags.Clap);
        Assert.Equal(1, sessionFull.ObjectStates[0].CompletedRepeats);

        // Return pass tick at 1750ms is back at (200, 100)
        sessionFull.Update(1750.0, new GameplayInputState(new Vector2(200f, 100f), 0, true), events);
        Assert.Equal(0.5, sessionFull.ObjectStates[0].SliderProgress01, precision: 3);

        // Tail at 2000ms is back at (100, 100)
        sessionFull.Update(2000.0, new GameplayInputState(new Vector2(100f, 100f), 0, true), events);
        Assert.Contains(events, e => e.IsSliderEdge && e.Sound == HitSoundFlags.Whistle);
        Assert.Equal(HitJudgment.Hit300, sessionFull.ObjectStates[0].FinalJudgment);
        Assert.Equal(5, sessionFull.Combo);

        // Missing a tick breaks combo and drops final verdict to Hit100 (4/5 checkpoints >= 50%)
        var sessionMissTick = new GameplaySession(map);
        sessionMissTick.Update(1000.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        sessionMissTick.Update(1250.0, new GameplayInputState(new Vector2(100f, 100f), 0, false), events); // released at tick
        Assert.Contains(events, e => e.IsComboBreak);
        Assert.Equal(0, sessionMissTick.Combo);
        sessionMissTick.Update(1500.0, new GameplayInputState(new Vector2(300f, 100f), 0, true), events);
        sessionMissTick.Update(1750.0, new GameplayInputState(new Vector2(200f, 100f), 0, true), events);
        sessionMissTick.Update(2000.0, new GameplayInputState(new Vector2(100f, 100f), 0, true), events);
        Assert.Equal(HitJudgment.Hit100, sessionMissTick.ObjectStates[0].FinalJudgment);
    }

    [Fact]
    public void HpSystem_FailsAtZeroWhenNoFailDisabled_AndRecoversProperly()
    {
        var hp = new HpSystem(hp: 10f, drainMultiplier: 1.0f, noFail: false);
        Assert.Equal(100.0, hp.CurrentHp);
        Assert.False(hp.IsFailed);

        // Miss penalty at HP=10 is -(6.5 + 11.0) = -17.5 -> 6 misses drop 100 -> 0
        for (int i = 0; i < 6; i++)
            hp.ApplyJudgment(HitJudgment.Miss);

        Assert.Equal(0.0, hp.CurrentHp);
        Assert.True(hp.IsFailed);

        // Once failed, healing does not resurrect
        hp.ApplyJudgment(HitJudgment.Hit300);
        Assert.True(hp.IsFailed);
    }

    [Fact]
    public void Slider_ShortSliderUnclickedHeadWithHoldActive_BreaksComboAndMarksHeadMissed()
    {
        var map = new Beatmap
        {
            Id = "short-slider-head-miss",
            Cs = 4f,
            Od = 8f, // w50 = 120ms > 80ms slider duration
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new HitCircle { StartTimeMs = 500, Position = new Vector2(100f, 100f) },
                new Slider
                {
                    StartTimeMs = 1000,
                    EndTimeMs = 1080,
                    Position = new Vector2(100f, 100f),
                    CurveType = SliderCurveType.Linear,
                    ControlPoints = [new Vector2(100f, 100f), new Vector2(150f, 100f)],
                    Repeats = 1,
                    PixelLength = 50.0,
                    TickTimesMs = [],
                    EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Whistle],
                    HitSound = HitSoundFlags.Normal
                }
            ]
        };

        var session = new GameplaySession(map);
        var events = new List<HitEvent>();

        // Hit preceding circle to establish Combo == 1 and keep hold active into short slider
        session.Update(500.0, new GameplayInputState(new Vector2(100f, 100f), 1, true), events);
        Assert.Equal(1, session.Combo);

        // Hold over slider body without clicking slider head
        session.Update(1040.0, new GameplayInputState(new Vector2(125f, 100f), 0, true), events);
        session.Update(1080.0, new GameplayInputState(new Vector2(150f, 100f), 0, true), events);

        ObjectRuntimeState sliderState = session.ObjectStates[1];
        Assert.True(sliderState.IsCompleted);
        Assert.False(sliderState.IsHeadHit);
        Assert.True(sliderState.IsHeadMissed);
        Assert.Equal(HitJudgment.Hit100, sliderState.FinalJudgment);
        Assert.Contains(events, e => e.IsComboBreak);
        Assert.Equal(1, session.MaxCombo);
        Assert.Equal(1, session.Combo);
        Assert.True(session.CurrentHp < 98.0, $"Expected slider break HP penalty to apply, got {session.CurrentHp:F2}");
    }

    private static Beatmap CreateLinearSliderBeatmap(float od, float cs, float hp) => new()
    {
        Id = "slider-test",
        Cs = cs,
        Od = od,
        Ar = 9f,
        Hp = hp,
        Objects =
        [
            new Slider
            {
                StartTimeMs = 1000,
                EndTimeMs = 1500,
                Position = new Vector2(100f, 100f),
                CurveType = SliderCurveType.Linear,
                ControlPoints = [new Vector2(100f, 100f), new Vector2(200f, 100f)],
                Repeats = 1,
                PixelLength = 100.0,
                TickTimesMs = [1250.0],
                EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Whistle],
                HitSound = HitSoundFlags.Normal
            }
        ]
    };

    [Fact]
    public void PlaybackSpeedUpTo4x_ScalesStarRatingAwardsBonusScoreAndPersistsInSettings()
    {
        var map = new Beatmap
        {
            Id = "speed-4x-test",
            Cs = 4f,
            Od = 8f,
            Ar = 9f,
            Hp = 5f,
            Objects =
            [
                new HitCircle { StartTimeMs = 1000, Position = new Vector2(100f, 100f) },
                new HitCircle { StartTimeMs = 1400, Position = new Vector2(360f, 260f) },
                new HitCircle { StartTimeMs = 1800, Position = new Vector2(120f, 280f) },
                new HitCircle { StartTimeMs = 2200, Position = new Vector2(380f, 120f) }
            ]
        };

        var srCalc = new OsuDaShopee.Core.Generator.StarRatingCalculator();
        double sr1x = srCalc.ComputeStarRating(map, 1.0);
        double sr2x = srCalc.ComputeStarRating(map, 2.0);
        double sr4x = srCalc.ComputeStarRating(map, 4.0);
        Assert.True(sr1x < sr2x && sr2x < sr4x, $"Expected SR 1x ({sr1x:F2}) < 2x ({sr2x:F2}) < 4x ({sr4x:F2})");

        var session1x = new GameplaySession(map, noFail: false, playbackRate: 1.0);
        var session4x = new GameplaySession(map, noFail: false, playbackRate: 4.0);
        var events = new List<HitEvent>();

        foreach (HitObject obj in map.Objects)
        {
            session1x.Update(obj.StartTimeMs, new GameplayInputState(obj.Position, 1, true), events);
            session4x.Update(obj.StartTimeMs, new GameplayInputState(obj.Position, 1, true), events);
        }

        Assert.Equal(4, session4x.Count300);
        Assert.Equal(0, session4x.CountMiss);
        Assert.True(session4x.Score > session1x.Score, $"Expected 4x speed score ({session4x.Score}) > 1x score ({session1x.Score})");

        var settings = new OsuDaShopee.Core.Settings.UserSettings { PlaybackSpeed = 4.0f };
        string json = settings.ToJson();
        OsuDaShopee.Core.Settings.UserSettings parsed = OsuDaShopee.Core.Settings.UserSettings.FromJson(json);
        Assert.Equal(4.0f, parsed.PlaybackSpeed, precision: 3);

        parsed.PlaybackSpeed = 12.0f;
        Assert.Equal(4.0f, parsed.PlaybackSpeed, precision: 3);
        parsed.PlaybackSpeed = 0.1f;
        Assert.Equal(0.5f, parsed.PlaybackSpeed, precision: 3);
    }

    [Fact]
    public void ApproachCircle_ScalesFrom4xTo1x_FadesInOverFadeInMs_AndEvaluatesHitWindows()
    {
        double preempt = DifficultyMetrics.PreemptMs(9f); // 600ms
        double fadeIn = DifficultyMetrics.FadeInMs(9f);   // 400ms
        const double hitTime = 2000.0;

        // Starts at exactly 4.0x at (hitTime - preempt)
        Assert.Equal(4.0f, DifficultyMetrics.ApproachCircleScale(hitTime, hitTime - preempt, preempt), precision: 4);
        // Midpoint is exactly 2.5x
        Assert.Equal(2.5f, DifficultyMetrics.ApproachCircleScale(hitTime, hitTime - preempt * 0.5, preempt), precision: 4);
        // Closes to exactly 1.0x at hitTime and clamps to 1.0x afterwards
        Assert.Equal(1.0f, DifficultyMetrics.ApproachCircleScale(hitTime, hitTime, preempt), precision: 4);
        Assert.Equal(1.0f, DifficultyMetrics.ApproachCircleScale(hitTime, hitTime + 50.0, preempt), precision: 4);

        // Smooth fade-in: 0 at appear time, rising through fadeIn, full 0.90 at hitTime, fading in late window
        Assert.Equal(0.0f, DifficultyMetrics.ApproachCircleAlpha(hitTime, hitTime - preempt, preempt, fadeIn, 120.0), precision: 4);
        float midFade = DifficultyMetrics.ApproachCircleAlpha(hitTime, hitTime - preempt + fadeIn * 0.5, preempt, fadeIn, 120.0);
        Assert.InRange(midFade, 0.45f, 0.85f);
        Assert.Equal(DifficultyMetrics.ApproachCircleMaxAlpha, DifficultyMetrics.ApproachCircleAlpha(hitTime, hitTime, preempt, fadeIn, 120.0), precision: 4);
        float lateFade = DifficultyMetrics.ApproachCircleAlpha(hitTime, hitTime + 60.0, preempt, fadeIn, 120.0);
        Assert.InRange(lateFade, 0.35f, 0.55f);

        // Exact OD=8 hit windows: 300 <= 32ms, 100 <= 76ms, 50 <= 120ms, > 120ms = Miss
        var (w300, w100, w50, _) = DifficultyMetrics.HitWindowsMs(8f);
        Assert.Equal(HitJudgment.Hit300, DifficultyMetrics.EvaluateHitJudgment(0.0, w300, w100, w50));
        Assert.Equal(HitJudgment.Hit300, DifficultyMetrics.EvaluateHitJudgment(32.0, w300, w100, w50));
        Assert.Equal(HitJudgment.Hit100, DifficultyMetrics.EvaluateHitJudgment(32.1, w300, w100, w50));
        Assert.Equal(HitJudgment.Hit100, DifficultyMetrics.EvaluateHitJudgment(76.0, w300, w100, w50));
        Assert.Equal(HitJudgment.Hit50, DifficultyMetrics.EvaluateHitJudgment(76.1, w300, w100, w50));
        Assert.Equal(HitJudgment.Hit50, DifficultyMetrics.EvaluateHitJudgment(120.0, w300, w100, w50));
        Assert.Equal(HitJudgment.Miss, DifficultyMetrics.EvaluateHitJudgment(120.1, w300, w100, w50));
    }

    [Fact]
    public void AutoplayController_ClearsCirclesSlidersAndSpinnersWith100PercentSS()
    {
        var map = new Beatmap
        {
            Id = "autoplay-ss-test",
            Cs = 4f,
            Od = 8f,
            Ar = 9f,
            Hp = 6f,
            Objects =
            [
                new HitCircle { StartTimeMs = 500, Position = new Vector2(120f, 120f), HitSound = HitSoundFlags.Normal },
                new HitCircle { StartTimeMs = 800, Position = new Vector2(360f, 240f), HitSound = HitSoundFlags.Clap },
                new Slider
                {
                    StartTimeMs = 1200,
                    EndTimeMs = 2000,
                    Position = new Vector2(120f, 200f),
                    CurveType = SliderCurveType.Linear,
                    ControlPoints = [new Vector2(120f, 200f), new Vector2(340f, 200f)],
                    Repeats = 2,
                    PixelLength = 220.0,
                    TickTimesMs = [1400.0, 1800.0],
                    EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Clap, HitSoundFlags.Whistle],
                    HitSound = HitSoundFlags.Normal
                },
                new Spinner
                {
                    StartTimeMs = 2400,
                    EndTimeMs = 3600,
                    Position = new Vector2(256f, 192f),
                    HitSound = HitSoundFlags.Finish
                }
            ]
        };

        var session = new GameplaySession(map, noFail: false, playbackRate: 1.0);
        var auto = new AutoplayController(map);
        var events = new List<HitEvent>();

        // Simulate 120Hz gameplay steps from t=0ms to t=3800ms
        for (double t = 0.0; t <= 3800.0; t += 1000.0 / 120.0)
        {
            GameplayInputState autoInput = auto.Sample(t, session.ObjectStates);
            session.Update(t, autoInput, events);
        }

        Assert.True(session.IsFinished);
        Assert.False(session.IsFailed);
        Assert.Equal(4, session.Count300);
        Assert.Equal(0, session.Count100);
        Assert.Equal(0, session.Count50);
        Assert.Equal(0, session.CountMiss);
        Assert.Equal(100.0, session.Accuracy, precision: 6);
        Assert.Equal(Grade.SS, session.BuildScoreRecord().Grade);
    }
}
