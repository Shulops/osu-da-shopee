using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Gameplay;

public readonly record struct GameplayInputState(
    Vector2 CursorPlayfieldPos,
    int PressEventsThisFrame,
    bool AnyHoldActive);

public readonly record struct HitEvent(
    double TimeMs,
    Vector2 Position,
    HitJudgment Judgment,
    double HitErrorMs,
    HitSoundFlags Sound,
    bool IsComboBreak,
    bool IsComboBurst,
    bool IsShake,
    bool IsSliderTick = false,
    bool IsSliderEdge = false,
    bool IsSpinnerBonus = false);

public sealed class ObjectRuntimeState
{
    internal ObjectRuntimeState(int index, SliderCurve? curve, Vector2 initialBallPos, double[]? sortedTickTimesMs)
    {
        Index = index;
        Curve = curve;
        SliderBallPos = initialBallPos;
        SortedTickTimesMs = sortedTickTimesMs;
    }

    public int Index { get; }
    public bool IsCompleted { get; set; }
    public bool IsHeadHit { get; set; }
    public bool IsHeadMissed { get; set; }
    public HitJudgment FinalJudgment { get; set; }
    public double LastShakeTimeMs { get; set; } = double.NegativeInfinity;
    public double CompletedTimeMs { get; set; } = double.NegativeInfinity;
    public bool SliderTracking { get; set; }
    public double SliderProgress01 { get; set; }
    public Vector2 SliderBallPos { get; set; }
    public int NextTickIndex { get; set; }
    public int CompletedRepeats { get; set; }
    public double SpinnerProgress01 { get; set; }
    public double SpinnerRpm { get; set; }
    public int SpinnerBonusSpins { get; set; }
    public double SpinnerTotalAngleRad { get; set; }
    public SliderCurve? Curve { get; }

    internal bool TailTracked { get; set; }
    internal int CheckpointsHit { get; set; }
    internal bool JustHitHeadThisFrame { get; set; }
    internal double[]? SortedTickTimesMs { get; }
    internal bool HasPrevSpinnerAngle { get; set; }
    internal double PrevSpinnerAngleRad { get; set; }
}

/// <summary>
/// Deterministic osu!standard gameplay engine handling spatial notelock, early-click shake,
/// classic slider tracking/leniency, spinner angular accumulation, scoring, and HP drain.
/// </summary>
public sealed class GameplaySession
{
    private const double EarlyShakeWindowMs = 400.0;
    private const double SliderTailLeniencyMs = 36.0;
    private const float SliderFollowExpandFactor = 2.4f;
    private const float SpinnerDeadzonePx = 8.0f;
    private static readonly Vector2 SpinnerCenter = new(256f, 192f);

    private readonly HitObject[] _objects;
    private readonly ObjectRuntimeState[] _states;
    private readonly HpSystem.DrainInterval[] _activeDrainIntervals;
    private readonly HpSystem _hp;
    private readonly List<double> _hitErrorsMs;

    private readonly float _circleRadius;
    private readonly double _w300;
    private readonly double _w100;
    private readonly double _w50;
    private readonly double _missWindow;
    private readonly int _diffMult;
    private readonly double _playbackRate;
    private readonly double _speedScoreMultiplier;
    private readonly GameplayMods _mods;
    private readonly bool _noFail;
    private readonly bool _autoplay;

    private double _lastUpdateTimeMs = double.NaN;
    private int _completedCount;

    public GameplaySession(
        Beatmap beatmap,
        bool noFail = false,
        double playbackRate = 1.0,
        GameplayMods mods = GameplayMods.None,
        bool autoplay = false)
    {
        ArgumentNullException.ThrowIfNull(beatmap);

        Beatmap = beatmap;
        _objects = HpSystem.SortObjectsByStartTime(beatmap.Objects);
        _states = new ObjectRuntimeState[_objects.Length];
        _hitErrorsMs = new List<double>(_objects.Length);

        for (int i = 0; i < _objects.Length; i++)
        {
            if (_objects[i] is Slider slider)
            {
                IReadOnlyList<Vector2> controlPoints = slider.ControlPoints.Count > 0
                    ? slider.ControlPoints
                    : [slider.Position];
                SliderCurve curve = SliderCurve.Build(slider.CurveType, controlPoints, slider.PixelLength);
                Vector2 initialPos = curve.PositionAtProgress(0.0);

                double sliderEndMs = System.Math.Max(slider.StartTimeMs, slider.EndTimeMs);
                double[]? ticks = null;
                if (slider.TickTimesMs.Count > 0)
                {
                    ticks = new double[slider.TickTimesMs.Count];
                    for (int t = 0; t < slider.TickTimesMs.Count; t++)
                        ticks[t] = System.Math.Clamp(slider.TickTimesMs[t], slider.StartTimeMs, sliderEndMs);
                    Array.Sort(ticks);
                }

                _states[i] = new ObjectRuntimeState(i, curve, initialPos, ticks);
            }
            else
            {
                _states[i] = new ObjectRuntimeState(i, null, Vector2.Zero, null);
            }
        }

        _mods = ModHelper.Normalize(mods);
        _noFail = noFail;
        _autoplay = autoplay;
        bool isRelaxOrAutopilot = (_mods & (GameplayMods.Relax | GameplayMods.Autopilot)) != 0;
        int extraLives = (_mods & GameplayMods.Easy) != 0 ? 2 : 0;

        _activeDrainIntervals = HpSystem.BuildActiveDrainIntervals(_objects, out _, out _);
        _hp = new HpSystem(beatmap.Hp, beatmap.HpDrainMultiplier, noFail || autoplay || isRelaxOrAutopilot, extraLives);

        _playbackRate = double.IsFinite(playbackRate) ? System.Math.Clamp(playbackRate, 0.50, 4.00) : 1.0;
        _speedScoreMultiplier = ModHelper.ComputeScoreMultiplier(_mods, noFail, _playbackRate);

        _circleRadius = DifficultyMetrics.CircleRadiusOsuPx(beatmap.Cs);
        (double baseW300, double baseW100, double baseW50, double baseMiss) = DifficultyMetrics.HitWindowsMs(beatmap.Od);
        if (_playbackRate > 1.50)
        {
            // Keep extreme high-speed rates (2x–4x) demanding yet physically hittable at 144Hz–240Hz
            _w300 = System.Math.Max(baseW300, 22.0 * _playbackRate);
            _w100 = System.Math.Max(baseW100, 56.0 * _playbackRate);
            _w50 = System.Math.Max(baseW50, 96.0 * _playbackRate);
            _missWindow = System.Math.Max(baseMiss, 140.0 * _playbackRate);
        }
        else
        {
            _w300 = baseW300;
            _w100 = baseW100;
            _w50 = baseW50;
            _missWindow = baseMiss;
        }
        _diffMult = DifficultyMetrics.DifficultyMultiplier(beatmap.Cs, beatmap.Od, beatmap.Hp);

        IsFinished = _objects.Length == 0;
    }

    public Beatmap Beatmap { get; }
    public double PlaybackRate => _playbackRate;
    public long Score { get; private set; }
    public int Combo { get; private set; }
    public int MaxCombo { get; private set; }
    public int Count300 { get; private set; }
    public int Count100 { get; private set; }
    public int Count50 { get; private set; }
    public int CountMiss { get; private set; }
    public double Accuracy => GradeCalculator.ComputeAccuracy(Count300, Count100, Count50, CountMiss);
    public double CurrentHp => _hp.CurrentHp;
    public int RemainingExtraLives => _hp.RemainingExtraLives;
    public GameplayMods Mods => _mods;
    public bool IsFailed => _hp.IsFailed;
    public bool IsFinished { get; private set; }
    public IReadOnlyList<double> HitErrorsMs => _hitErrorsMs;
    public IReadOnlyList<ObjectRuntimeState> ObjectStates => _states;

    public void Update(double currentTimeMs, GameplayInputState input, List<HitEvent> outEvents)
    {
        ArgumentNullException.ThrowIfNull(outEvents);
        outEvents.Clear();

        if (!double.IsFinite(currentTimeMs) || IsFailed)
            return;

        double prevTimeMs = double.IsNaN(_lastUpdateTimeMs) ? currentTimeMs : _lastUpdateTimeMs;
        double rawDtSec = currentTimeMs > prevTimeMs ? (currentTimeMs - prevTimeMs) / 1000.0 : 0.0;
        if (currentTimeMs > prevTimeMs || double.IsNaN(_lastUpdateTimeMs))
            _lastUpdateTimeMs = currentTimeMs;

        if (currentTimeMs > prevTimeMs)
        {
            double activeDrainSec = HpSystem.ActiveDrainSecondsBetween(_activeDrainIntervals, prevTimeMs, currentTimeMs);
            if (activeDrainSec > 0.0)
            {
                _hp.UpdateDrain(activeDrainSec, isDrainActive: true);
                if (IsFailed)
                    return;
            }
        }

        int pressCount = System.Math.Max(0, input.PressEventsThisFrame);
        for (int p = 0; p < pressCount; p++)
            ProcessPressEvent(currentTimeMs, input.CursorPlayfieldPos, outEvents);

        for (int i = 0; i < _objects.Length; i++)
        {
            ObjectRuntimeState state = _states[i];
            if (state.IsCompleted)
                continue;

            switch (_objects[i])
            {
                case HitCircle circle:
                    if (currentTimeMs > circle.StartTimeMs + _w50)
                        CompleteCircleMiss(state, circle, currentTimeMs, outEvents);
                    break;

                case Slider slider:
                    UpdateSlider(state, slider, currentTimeMs, input, outEvents);
                    state.JustHitHeadThisFrame = false;
                    break;

                case Spinner spinner:
                    UpdateSpinner(state, spinner, currentTimeMs, input, rawDtSec, outEvents);
                    break;
            }

            if (IsFailed)
                return;
        }

        IsFinished = _completedCount >= _objects.Length;
    }

    public PlayScoreRecord BuildScoreRecord()
    {
        double meanHitError = 0.0;
        if (_hitErrorsMs.Count > 0)
        {
            double sum = 0.0;
            for (int i = 0; i < _hitErrorsMs.Count; i++)
                sum += _hitErrorsMs[i];
            meanHitError = sum / _hitErrorsMs.Count;
        }

        double pp = PerformanceCalculator.ComputePp(
            Beatmap.StarRating,
            Beatmap.Od,
            Accuracy,
            MaxCombo,
            _objects.Length,
            CountMiss,
            _mods,
            _playbackRate);

        return new PlayScoreRecord
        {
            BeatmapId = Beatmap.Id,
            Difficulty = Beatmap.Difficulty,
            Score = Score,
            MaxCombo = MaxCombo,
            Accuracy = Accuracy,
            Pp = pp,
            ModsLabel = ModHelper.FormatBadgeString(_mods, _noFail, _autoplay, _playbackRate),
            Grade = GradeCalculator.ComputeGrade(Count300, Count100, Count50, CountMiss),
            Count300 = Count300,
            Count100 = Count100,
            Count50 = Count50,
            CountMiss = CountMiss,
            MeanHitErrorMs = meanHitError,
            PlayedAtUtc = DateTime.UtcNow
        };
    }

    private void ProcessPressEvent(double currentTimeMs, Vector2 cursorPos, List<HitEvent> outEvents)
    {
        int foundIndex = -1;
        double foundDelta = 0.0;
        Vector2 foundHeadPos = Vector2.Zero;

        for (int i = 0; i < _objects.Length; i++)
        {
            ObjectRuntimeState state = _states[i];
            if (state.IsCompleted || state.IsHeadHit || state.IsHeadMissed)
                continue;

            HitObject obj = _objects[i];
            if (obj is Spinner)
                continue;

            double delta = currentTimeMs - obj.StartTimeMs;
            if (delta < -EarlyShakeWindowMs)
                break;

            if (delta > _w50)
                continue;

            Vector2 headPos = GetHeadPosition(obj, state);
            if (Vector2.Distance(cursorPos, headPos) <= _circleRadius)
            {
                foundIndex = i;
                foundDelta = delta;
                foundHeadPos = headPos;
                break;
            }
        }

        if (foundIndex < 0)
            return;

        ObjectRuntimeState targetState = _states[foundIndex];
        HitObject targetObj = _objects[foundIndex];

        if (foundDelta < -_w50)
        {
            targetState.LastShakeTimeMs = currentTimeMs;
            outEvents.Add(new HitEvent(
                currentTimeMs,
                foundHeadPos,
                HitJudgment.None,
                foundDelta,
                HitSoundFlags.None,
                IsComboBreak: false,
                IsComboBurst: false,
                IsShake: true));
            return;
        }

        _hitErrorsMs.Add(foundDelta);

        if (targetObj is HitCircle circle)
        {
            double absDelta = System.Math.Abs(foundDelta);
            HitJudgment judgment = DifficultyMetrics.EvaluateHitJudgment(absDelta, _w300, _w100, _w50);
            if (judgment == HitJudgment.Miss)
            {
                CompleteCircleMiss(targetState, circle, currentTimeMs, outEvents);
                return;
            }

            IncrementJudgmentCount(judgment);
            bool isComboBurst = IncrementCombo();
            Score += ComputeScorePoints(BaseScore(judgment), Combo, _diffMult);
            _hp.ApplyJudgment(judgment);

            targetState.IsHeadHit = true;
            targetState.FinalJudgment = judgment;
            targetState.IsCompleted = true;
            targetState.CompletedTimeMs = currentTimeMs;
            _completedCount++;

            outEvents.Add(new HitEvent(
                currentTimeMs,
                foundHeadPos,
                judgment,
                foundDelta,
                circle.HitSound,
                IsComboBreak: false,
                IsComboBurst: isComboBurst,
                IsShake: false));
        }
        else if (targetObj is Slider slider)
        {
            targetState.IsHeadHit = true;
            targetState.JustHitHeadThisFrame = true;
            targetState.SliderTracking = true;
            targetState.CheckpointsHit++;

            bool isComboBurst = IncrementCombo();
            Score += 30L;

            outEvents.Add(new HitEvent(
                currentTimeMs,
                foundHeadPos,
                HitJudgment.None,
                foundDelta,
                GetSliderEdgeSound(slider, 0),
                IsComboBreak: false,
                IsComboBurst: isComboBurst,
                IsShake: false));
        }
    }

    private void CompleteCircleMiss(ObjectRuntimeState state, HitCircle circle, double currentTimeMs, List<HitEvent> outEvents)
    {
        state.FinalJudgment = HitJudgment.Miss;
        state.IsCompleted = true;
        state.CompletedTimeMs = currentTimeMs;
        _completedCount++;

        CountMiss++;
        bool brokeCombo = BreakCombo();
        _hp.ApplyJudgment(HitJudgment.Miss);

        outEvents.Add(new HitEvent(
            currentTimeMs,
            circle.Position,
            HitJudgment.Miss,
            0.0,
            HitSoundFlags.None,
            IsComboBreak: brokeCombo,
            IsComboBurst: false,
            IsShake: false));
    }

    private void UpdateSlider(
        ObjectRuntimeState state,
        Slider slider,
        double currentTimeMs,
        GameplayInputState input,
        List<HitEvent> outEvents)
    {
        double sliderEndMs = System.Math.Max(slider.StartTimeMs, slider.EndTimeMs);
        if (currentTimeMs < slider.StartTimeMs)
            return;

        if (!state.IsHeadHit && !state.IsHeadMissed && currentTimeMs > slider.StartTimeMs + _w50)
        {
            state.IsHeadMissed = true;
            ApplySliderBreakEvent(currentTimeMs, GetHeadPosition(slider, state), outEvents);
            if (IsFailed)
                return;
        }

        double totalDuration = System.Math.Max(1.0, sliderEndMs - slider.StartTimeMs);
        double spanT = System.Math.Clamp((currentTimeMs - slider.StartTimeMs) / totalDuration, 0.0, 1.0);
        int repeats = System.Math.Max(1, slider.Repeats);

        SliderCurve curve = state.Curve!;
        state.SliderProgress01 = ComputePingPongProgress(spanT, repeats);
        state.SliderBallPos = curve.PositionAtSpanProgress(spanT, repeats);

        float followRadius = state.SliderTracking
            ? _circleRadius * SliderFollowExpandFactor
            : _circleRadius;
        bool inFollowCircle = input.AnyHoldActive
            && Vector2.Distance(input.CursorPlayfieldPos, state.SliderBallPos) <= followRadius;
        state.SliderTracking = input.AnyHoldActive && (state.JustHitHeadThisFrame || inFollowCircle);

        if (currentTimeMs >= System.Math.Max(slider.StartTimeMs, sliderEndMs - SliderTailLeniencyMs)
            && state.SliderTracking)
        {
            state.TailTracked = true;
        }

        double[]? ticks = state.SortedTickTimesMs;
        if (ticks is not null)
        {
            while (state.NextTickIndex < ticks.Length && ticks[state.NextTickIndex] <= currentTimeMs)
            {
                double tickTime = ticks[state.NextTickIndex];
                double tickSpanT = System.Math.Clamp((tickTime - slider.StartTimeMs) / totalDuration, 0.0, 1.0);
                Vector2 tickPos = curve.PositionAtSpanProgress(tickSpanT, repeats);

                if (state.SliderTracking)
                {
                    Score += 10L;
                    bool isBurst = IncrementCombo();
                    state.CheckpointsHit++;
                    _hp.ApplySliderTick();

                    outEvents.Add(new HitEvent(
                        tickTime,
                        tickPos,
                        HitJudgment.None,
                        0.0,
                        HitSoundFlags.None,
                        IsComboBreak: false,
                        IsComboBurst: isBurst,
                        IsShake: false,
                        IsSliderTick: true));
                }
                else
                {
                    ApplySliderBreakEvent(tickTime, tickPos, outEvents);
                    if (IsFailed)
                        return;
                }

                state.NextTickIndex++;
            }
        }

        for (int r = state.CompletedRepeats + 1; r < repeats; r++)
        {
            double repeatTime = slider.StartTimeMs + totalDuration * r / repeats;
            if (repeatTime > currentTimeMs)
                break;

            Vector2 repeatPos = curve.PositionAtSpanProgress((double)r / repeats, repeats);
            if (state.SliderTracking)
            {
                Score += 30L;
                bool isBurst = IncrementCombo();
                state.CheckpointsHit++;
                _hp.ApplySliderTick();

                outEvents.Add(new HitEvent(
                    repeatTime,
                    repeatPos,
                    HitJudgment.None,
                    0.0,
                    GetSliderEdgeSound(slider, r),
                    IsComboBreak: false,
                    IsComboBurst: isBurst,
                    IsShake: false,
                    IsSliderEdge: true));
            }
            else
            {
                ApplySliderBreakEvent(repeatTime, repeatPos, outEvents);
                if (IsFailed)
                    return;
            }

            state.CompletedRepeats = r;
        }

        if (currentTimeMs >= sliderEndMs)
        {
            if (!state.IsHeadHit && !state.IsHeadMissed)
            {
                state.IsHeadMissed = true;
                ApplySliderBreakEvent(sliderEndMs, GetHeadPosition(slider, state), outEvents);
                if (IsFailed)
                    return;
            }

            Vector2 tailPos = curve.PositionAtSpanProgress(1.0, repeats);
            if (state.TailTracked || state.SliderTracking)
            {
                Score += 30L;
                bool isBurst = IncrementCombo();
                state.CheckpointsHit++;
                _hp.ApplySliderEnd();

                outEvents.Add(new HitEvent(
                    sliderEndMs,
                    tailPos,
                    HitJudgment.None,
                    0.0,
                    GetSliderEdgeSound(slider, repeats),
                    IsComboBreak: false,
                    IsComboBurst: isBurst,
                    IsShake: false,
                    IsSliderEdge: true));
            }

            int tickCount = ticks?.Length ?? 0;
            int totalCheckpoints = 1 + tickCount + System.Math.Max(0, repeats - 1) + 1;
            HitJudgment verdict = state.CheckpointsHit >= totalCheckpoints
                ? HitJudgment.Hit300
                : state.CheckpointsHit * 2 >= totalCheckpoints
                    ? HitJudgment.Hit100
                    : state.CheckpointsHit > 0
                        ? HitJudgment.Hit50
                        : HitJudgment.Miss;

            IncrementJudgmentCount(verdict);

            bool verdictBrokeCombo = false;
            if (verdict == HitJudgment.Miss)
            {
                verdictBrokeCombo = BreakCombo();
                _hp.ApplyJudgment(HitJudgment.Miss);
            }
            else
            {
                Score += ComputeScorePoints(BaseScore(verdict), Combo, _diffMult);
                _hp.ApplyJudgment(verdict);
            }

            outEvents.Add(new HitEvent(
                currentTimeMs,
                tailPos,
                verdict,
                0.0,
                HitSoundFlags.None,
                IsComboBreak: verdictBrokeCombo,
                IsComboBurst: false,
                IsShake: false));

            state.FinalJudgment = verdict;
            state.IsCompleted = true;
            state.CompletedTimeMs = currentTimeMs;
            state.SliderTracking = false;
            _completedCount++;
        }
    }

    private void UpdateSpinner(
        ObjectRuntimeState state,
        Spinner spinner,
        double currentTimeMs,
        GameplayInputState input,
        double rawDtSec,
        List<HitEvent> outEvents)
    {
        double spinnerEndMs = System.Math.Max(spinner.StartTimeMs, spinner.EndTimeMs);
        if (currentTimeMs < spinner.StartTimeMs)
            return;

        double durationSec = System.Math.Max(0.001, (spinnerEndMs - spinner.StartTimeMs) / 1000.0);
        double reqRotations = System.Math.Max(1.0, durationSec * (2.6 + 0.35 * Beatmap.Od));

        Vector2 deltaVec = input.CursorPlayfieldPos - SpinnerCenter;
        bool activeSpin = input.AnyHoldActive && deltaVec.Length() >= SpinnerDeadzonePx;

        if (activeSpin)
        {
            double angle = System.Math.Atan2(deltaVec.Y, deltaVec.X);
            if (state.HasPrevSpinnerAngle)
            {
                double deltaTheta = WrapPi(angle - state.PrevSpinnerAngleRad);
                double absDelta = System.Math.Abs(deltaTheta);
                if (double.IsFinite(absDelta) && absDelta > 0.0)
                {
                    int prevFullRotations = (int)System.Math.Floor(state.SpinnerTotalAngleRad / (2.0 * System.Math.PI));
                    state.SpinnerTotalAngleRad += absDelta;
                    double rotations = state.SpinnerTotalAngleRad / (2.0 * System.Math.PI);
                    int newFullRotations = (int)System.Math.Floor(rotations);

                    if (newFullRotations > prevFullRotations)
                        Score += (newFullRotations - prevFullRotations) * 100L;

                    int newBonusSpins = (int)System.Math.Floor(System.Math.Max(0.0, rotations - reqRotations));
                    while (state.SpinnerBonusSpins < newBonusSpins)
                    {
                        state.SpinnerBonusSpins++;
                        Score += 1000L;
                        _hp.ApplySpinnerBonus();

                        outEvents.Add(new HitEvent(
                            currentTimeMs,
                            SpinnerCenter,
                            HitJudgment.None,
                            0.0,
                            HitSoundFlags.None,
                            IsComboBreak: false,
                            IsComboBurst: false,
                            IsShake: false,
                            IsSpinnerBonus: true));
                    }

                    state.SpinnerProgress01 = System.Math.Clamp(rotations / reqRotations, 0.0, 1.0);
                }

                if (rawDtSec > 0.0)
                {
                    double instantRpm = (System.Math.Abs(deltaTheta) / (2.0 * System.Math.PI)) / (rawDtSec / 60.0);
                    if (double.IsFinite(instantRpm))
                    {
                        state.SpinnerRpm = state.SpinnerRpm <= 0.0
                            ? instantRpm
                            : state.SpinnerRpm * 0.75 + instantRpm * 0.25;
                    }
                }
            }

            state.PrevSpinnerAngleRad = angle;
            state.HasPrevSpinnerAngle = true;
        }
        else
        {
            state.HasPrevSpinnerAngle = false;
            if (rawDtSec > 0.0)
                state.SpinnerRpm *= System.Math.Exp(-rawDtSec * 8.0);
        }

        if (currentTimeMs >= spinnerEndMs)
        {
            double progress = state.SpinnerProgress01;
            HitJudgment verdict = progress >= 1.0
                ? HitJudgment.Hit300
                : progress >= 0.75
                    ? HitJudgment.Hit100
                    : progress >= 0.50
                        ? HitJudgment.Hit50
                        : HitJudgment.Miss;

            IncrementJudgmentCount(verdict);

            bool brokeCombo = false;
            bool isBurst = false;
            if (verdict == HitJudgment.Miss)
            {
                brokeCombo = BreakCombo();
                _hp.ApplyJudgment(HitJudgment.Miss);
            }
            else
            {
                isBurst = IncrementCombo();
                Score += ComputeScorePoints(BaseScore(verdict), Combo, _diffMult);
                _hp.ApplyJudgment(verdict);
            }

            outEvents.Add(new HitEvent(
                currentTimeMs,
                SpinnerCenter,
                verdict,
                0.0,
                spinner.HitSound,
                IsComboBreak: brokeCombo,
                IsComboBurst: isBurst,
                IsShake: false));

            state.FinalJudgment = verdict;
            state.IsCompleted = true;
            state.CompletedTimeMs = currentTimeMs;
            state.SpinnerRpm = 0.0;
            _completedCount++;
        }
    }

    private void ApplySliderBreakEvent(double timeMs, Vector2 position, List<HitEvent> outEvents)
    {
        bool brokeCombo = BreakCombo();
        _hp.ApplySliderBreak();
        if (brokeCombo)
        {
            outEvents.Add(new HitEvent(
                timeMs,
                position,
                HitJudgment.None,
                0.0,
                HitSoundFlags.None,
                IsComboBreak: true,
                IsComboBurst: false,
                IsShake: false));
        }
    }

    private void IncrementJudgmentCount(HitJudgment judgment)
    {
        switch (judgment)
        {
            case HitJudgment.Hit300: Count300++; break;
            case HitJudgment.Hit100: Count100++; break;
            case HitJudgment.Hit50: Count50++; break;
            case HitJudgment.Miss: CountMiss++; break;
        }
    }

    private bool IncrementCombo()
    {
        Combo++;
        if (Combo > MaxCombo)
            MaxCombo = Combo;
        return Combo > 0 && Combo % 50 == 0;
    }

    private bool BreakCombo()
    {
        bool hadCombo = Combo > 0;
        Combo = 0;
        return hadCombo;
    }

    private static long BaseScore(HitJudgment judgment) => judgment switch
    {
        HitJudgment.Hit300 => 300L,
        HitJudgment.Hit100 => 100L,
        HitJudgment.Hit50 => 50L,
        _ => 0L
    };

    private long ComputeScorePoints(long basePts, int combo, int diffMult)
    {
        long raw = basePts + (long)System.Math.Round(basePts * (System.Math.Max(0, combo - 1) * diffMult) / 25.0);
        return System.Math.Abs(_speedScoreMultiplier - 1.0) < 1e-6
            ? raw
            : (long)System.Math.Round(raw * _speedScoreMultiplier);
    }

    private static Vector2 GetHeadPosition(HitObject obj, ObjectRuntimeState state) =>
        state.Curve is not null ? state.Curve.PositionAtProgress(0.0) : obj.Position;

    private static HitSoundFlags GetSliderEdgeSound(Slider slider, int edgeIndex) =>
        edgeIndex >= 0 && edgeIndex < slider.EdgeHitSounds.Count
            ? slider.EdgeHitSounds[edgeIndex]
            : slider.HitSound;

    private static double ComputePingPongProgress(double totalSpanProgress, int repeats)
    {
        int spanCount = repeats < 1 ? 1 : repeats;
        double total = System.Math.Clamp(totalSpanProgress, 0.0, 1.0);
        double scaled = total * spanCount;
        int spanIndex = (int)System.Math.Floor(scaled);

        double local;
        if (spanIndex >= spanCount)
        {
            spanIndex = spanCount - 1;
            local = 1.0;
        }
        else
        {
            local = scaled - spanIndex;
        }

        if ((spanIndex & 1) == 1)
            local = 1.0 - local;

        return local;
    }

    private static double WrapPi(double angleDiff)
    {
        while (angleDiff > System.Math.PI)
            angleDiff -= 2.0 * System.Math.PI;
        while (angleDiff < -System.Math.PI)
            angleDiff += 2.0 * System.Math.PI;
        return angleDiff;
    }
}
