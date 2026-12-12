using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

public sealed class GameplayContext
{
    public required BeatmapSetMetadata Metadata { get; init; }
    public required Beatmap Beatmap { get; init; }
    public required float[] StereoPcm { get; init; }
    public required int SampleRate { get; init; }
    public Texture2D? BlurredBackgroundTexture { get; init; }
    public Action<PlayScoreRecord>? OnCompleted { get; init; }
    public Action<ReplayData>? OnReplayRecorded { get; init; }
    public Action<ReplayData>? OnWatchReplay { get; init; }
    public ReplayData? ReplayToPlay { get; init; }
    public Action? OnExitToMenu { get; init; }
    public Action? OnOpenSettings { get; init; }
}

/// <summary>
/// Borderless, open-playfield osu!standard gameplay screen with reverse-order SDF object rendering,
/// depth-buffered slider FBOs, pre-allocated particle/popup pools, edge-pinned HUD, and smooth pause/resume.
/// </summary>
public sealed class GameplayScreen : IGameScreen
{
    private const double LeadInStartMs = -1800.0;
    private const double CompletionOutroSec = 1.2;
    private const double HitFadeOutMs = 220.0;
    private const double ShakeDurationMs = 140.0;
    private const int ParticlePoolSize = 128;
    private const int PopupPoolSize = 32;
    private const int ErrorTickPoolSize = 48;
    private const float ErrorTickLifetimeSec = 3.5f;
    private const float FollowExpandTarget = 2.40f;

    private static readonly string[] PreCachedComboNumbers = BuildComboNumberCache(128);
    private static readonly Vector2 SpinnerCenter = new(256f, 192f);

    private readonly GameplayContext _context;
    private readonly AudioEngine _audio;
    private readonly UserSettings _settings;
    private readonly ThemeManager _themes;
    private readonly ShaderLibrary _shaders;
    private readonly FontManager _fonts;
    private readonly SliderRenderer _sliders;
    private readonly CursorTrailRenderer _cursorTrail;
    private readonly InputManager _input;
    private readonly ScreenManager _screens;
    private readonly OsuSkinManager? _skin;

    private readonly PauseOverlay _pauseOverlay;
    private readonly FailOverlay _failOverlay;

    private readonly HitObject[] _sortedObjects;
    private readonly bool[] _wasCompleted;
    private readonly float[] _sliderFollowScales;
    private readonly int[] _newlyCompletedIndices = new int[32];
    private int _newlyCompletedCount;
    private readonly List<HitEvent> _hitEvents = new(32);
    private readonly Particle[] _particles = new Particle[ParticlePoolSize];
    private readonly JudgmentPopup[] _popups = new JudgmentPopup[PopupPoolSize];
    private readonly ErrorTick[] _errorTicks = new ErrorTick[ErrorTickPoolSize];
    private readonly FlyingMissXPool _flyingMisses = new();
    private readonly float[] _spectrumBars = new float[32];

    private readonly Beatmap _playableBeatmap;
    private readonly GameplayMods _activeMods;
    private readonly bool _noFailEnabled;
    private readonly bool _isReplayPlayback;
    private readonly bool _isHidden;
    private readonly bool _isFlashlight;
    private readonly bool _isRelax;
    private readonly bool _isAutopilot;
    private readonly string _activeModsBadge;
    private readonly float _circleRadius;
    private readonly double _playbackRate;
    private readonly bool _autoplayEnabled;
    private readonly AutoplayController? _autoplay;
    private readonly ReplayPlayer? _replayPlayer;
    private readonly ReplayRecorder? _replayRecorder;
    private Vector2 _activeCursorScreenPos;
    private bool _anyInputDown;
    private int _lastRelaxAutoHitIndex = -1;
    private double _preemptMs;
    private double _fadeInMs;
    private float _appliedArOverride = -1f;
    private readonly double _w300;
    private readonly double _w100;
    private readonly double _w50;
    private readonly double _firstObjectTimeMs;
    private readonly double _mapEndMs;
    private bool _introSkipped;

    private GameplaySession _session;
    private PlayfieldTransform _playfield;
    private int _lastScreenW;
    private int _lastScreenH;
    private VisualThemeId _lastThemeId;

    private bool _isPaused;
    private bool _isFailed;
    private bool _completedTriggered;
    private double _finishOutroSec;
    private double _bgTimeSec;
    private double _pauseTimeMs;
    private double _resumeBannerUntilMs = double.NegativeInfinity;
    private double _resumeTotalRewindMs;
    private double _sliderSlideCooldownSec;

    private double _smoothedHp = 100.0;
    private double _displayedScore;
    private float _comboPopTimer;
    private int _lastObservedCombo;
    private float _comboBurstTimer;
    private int _comboBurstVal;
    private string _comboBurstText = string.Empty;

    private int _particleCursor;
    private int _popupCursor;
    private int _errorTickCursor;
    private float _smoothedErrorMeanMs;

    // Cached HUD strings to eliminate per-frame string allocations on steady frames
    private long _cachedScore = -1;
    private string _cachedScoreStr = "00,000,000";
    private int _cachedAccBasis = -1;
    private string _cachedAccStr = "100.00%";
    private int _cachedCombo = -1;
    private string _cachedComboStr = "0x";
    private int _cachedCurSec = -1;
    private int _cachedTotalSec = -1;
    private string _cachedTimeStr = "00:00 / 00:00";
    private int _cachedRpm = -1;
    private string _cachedRpmStr = "0 RPM";
    private int _cachedBonusSpins = -1;
    private string _cachedBonusStr = string.Empty;
    private int _lastKey1Code = int.MinValue;
    private int _lastKey2Code = int.MinValue;
    private string _cachedKey1Label = "Z";
    private string _cachedKey2Label = "X";
    private readonly int[] _cachedKeyCounts = [-1, -1, -1, -1];
    private readonly string[] _cachedKeyCountStrs = ["0", "0", "0", "0"];

    public GameplayScreen(
        GameplayContext context,
        AudioEngine audio,
        UserSettings settings,
        ThemeManager themes,
        ShaderLibrary shaders,
        FontManager fonts,
        SliderRenderer sliders,
        CursorTrailRenderer cursorTrail,
        InputManager input,
        ScreenManager screens,
        OsuSkinManager? skin = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(shaders);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(sliders);
        ArgumentNullException.ThrowIfNull(cursorTrail);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(screens);

        _context = context;
        _audio = audio;
        _settings = settings;
        _themes = themes;
        _shaders = shaders;
        _fonts = fonts;
        _sliders = sliders;
        _cursorTrail = cursorTrail;
        _input = input;
        _screens = screens;
        _skin = skin;

        _pauseOverlay = new PauseOverlay(themes, fonts, audio, settings);
        _failOverlay = new FailOverlay(themes, fonts, audio);

        _isReplayPlayback = context.ReplayToPlay is not null;
        _activeMods = ModHelper.Normalize(_isReplayPlayback ? context.ReplayToPlay!.Mods : settings.ActiveMods);
        _noFailEnabled = _isReplayPlayback ? context.ReplayToPlay!.NoFailEnabled : settings.NoFailEnabled;
        double rawSpeed = _isReplayPlayback ? context.ReplayToPlay!.PlaybackSpeed : settings.PlaybackSpeed;
        _playbackRate = double.IsFinite(rawSpeed) ? Math.Clamp(rawSpeed, 0.50, 4.00) : 1.0;
        _autoplayEnabled = !_isReplayPlayback && settings.AutoplayEnabled;
        _isHidden = (_activeMods & GameplayMods.Hidden) != 0;
        _isFlashlight = (_activeMods & GameplayMods.Flashlight) != 0;
        _isRelax = !_isReplayPlayback && !_autoplayEnabled && (_activeMods & GameplayMods.Relax) != 0;
        _isAutopilot = !_isReplayPlayback && !_autoplayEnabled && (_activeMods & GameplayMods.Autopilot) != 0;
        _activeModsBadge = ModHelper.FormatBadgeString(_activeMods, _noFailEnabled, _autoplayEnabled, 1.0);

        _playableBeatmap = ModHelper.PreparePlayableBeatmap(context.Beatmap, _activeMods);
        _sortedObjects = SortObjectsStable(_playableBeatmap.Objects);
        _wasCompleted = new bool[_sortedObjects.Length];
        _sliderFollowScales = new float[_sortedObjects.Length];
        Array.Fill(_sliderFollowScales, 1.0f);

        _autoplay = (_autoplayEnabled || _isAutopilot) ? new AutoplayController(_playableBeatmap) : null;
        _replayPlayer = _isReplayPlayback ? new ReplayPlayer(context.ReplayToPlay!) : null;
        _replayRecorder = (!_isReplayPlayback && !_autoplayEnabled)
            ? new ReplayRecorder()
            : null;
        _circleRadius = DifficultyMetrics.CircleRadiusOsuPx(_playableBeatmap.Cs);
        SyncApproachRate();
        (double bw300, double bw100, double bw50, _) = DifficultyMetrics.HitWindowsMs(_playableBeatmap.Od);
        _w300 = _playbackRate > 1.50 ? Math.Max(bw300, 22.0 * _playbackRate) : bw300;
        _w100 = _playbackRate > 1.50 ? Math.Max(bw100, 56.0 * _playbackRate) : bw100;
        _w50 = _playbackRate > 1.50 ? Math.Max(bw50, 96.0 * _playbackRate) : bw50;

        _firstObjectTimeMs = _sortedObjects.Length > 0 ? _sortedObjects[0].StartTimeMs : 0.0;
        double maxObjEnd = 1000.0;
        for (int i = 0; i < _sortedObjects.Length; i++)
        {
            double end = Math.Max(_sortedObjects[i].StartTimeMs, _sortedObjects[i].EndTimeMs);
            if (end > maxObjEnd)
                maxObjEnd = end;
        }
        _mapEndMs = Math.Max(maxObjEnd, context.Metadata.DurationMs);

        _session = new GameplaySession(_playableBeatmap, _noFailEnabled, _playbackRate, _activeMods, _autoplayEnabled);
        _playfield = PlayfieldTransform.Create(1280f, 720f);
    }

    public void OnEnter()
    {
        _lastScreenW = Math.Max(1, Raylib.GetScreenWidth());
        _lastScreenH = Math.Max(1, Raylib.GetScreenHeight());
        _playfield = PlayfieldTransform.Create(_lastScreenW, _lastScreenH);
        _lastThemeId = _themes.Current.Id;
        _sliders.InvalidateAll();

        RestartTrack();
    }

    public void OnExit()
    {
        _audio.PauseGameplay();
        _audio.UnloadTrack();
        _input.ExitGameplay();
        _sliders.InvalidateAll();
    }

    public void Update(double dtSec)
    {
        double rawDtSec = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.5) : 0.0;
        double safeDtSec = Math.Min(rawDtSec, 0.05);
        _bgTimeSec += safeDtSec;

        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        EnsureViewportAndThemeSynced(screenW, screenH);

        ApplyEffectiveAudioSettings();
        SyncApproachRate();

        if (_isFailed)
        {
            FailAction failAction = _failOverlay.Update(safeDtSec);
            if (failAction == FailAction.Retry)
                RestartTrack();
            else if (failAction == FailAction.Quit)
                ExitToMenu();
            return;
        }

        if (_isPaused)
        {
            PauseAction pauseAction = _pauseOverlay.Update(safeDtSec);
            switch (pauseAction)
            {
                case PauseAction.Resume:
                    BeginResumeFromPause();
                    break;
                case PauseAction.Retry:
                    RestartTrack();
                    break;
                case PauseAction.Settings:
                    _context.OnOpenSettings?.Invoke();
                    break;
                case PauseAction.Quit:
                    ExitToMenu();
                    break;
            }
            return;
        }

        if (_settings.RetryKey > 0 && Raylib.IsKeyPressed((KeyboardKey)_settings.RetryKey))
        {
            RestartTrack();
            return;
        }

        if (!_session.IsFinished && IsPauseKeyPressed())
        {
            PauseGame();
            return;
        }

        // Pass unclamped real frame delta to SyncClock so FPS drops/spikes never desync the audio clock!
        _audio.UpdateClock(rawDtSec * 1000.0);
        double currentTimeMs = _audio.Clock.CurrentTimeMs;

        // Allow skipping long intros (> 5s before first clickable note) with Spacebar
        if (CanSkipIntro(currentTimeMs, out double keySkipTargetMs) && Raylib.IsKeyPressed(KeyboardKey.Space))
        {
            SkipIntroTo(keySkipTargetMs);
            currentTimeMs = _audio.Clock.CurrentTimeMs;
        }

        GameplayInputState input;
        if (_isReplayPlayback && _replayPlayer is not null)
        {
            input = _replayPlayer.Sample(currentTimeMs);
            _activeCursorScreenPos = _playfield.PlayfieldToScreen(input.CursorPlayfieldPos);
            _input.SampleFromRawState(
                input.CursorPlayfieldPos,
                _replayPlayer.Key1Down,
                _replayPlayer.Key2Down,
                _replayPlayer.Mouse1Down,
                _replayPlayer.Mouse2Down,
                true);
            _anyInputDown = _replayPlayer.Key1Down || _replayPlayer.Key2Down || _replayPlayer.Mouse1Down || _replayPlayer.Mouse2Down;
            _cursorTrail.Push(_activeCursorScreenPos, _bgTimeSec);
        }
        else if (_autoplayEnabled && _autoplay is not null)
        {
            input = _autoplay.Sample(currentTimeMs, _session.ObjectStates);
            _activeCursorScreenPos = _playfield.PlayfieldToScreen(input.CursorPlayfieldPos);
            _input.SampleFromRawState(
                input.CursorPlayfieldPos,
                _autoplay.LastKey1Down,
                _autoplay.LastKey2Down,
                false,
                false,
                true);
            _anyInputDown = _autoplay.LastKey1Down || _autoplay.LastKey2Down;
            _cursorTrail.Push(_activeCursorScreenPos, _bgTimeSec);
        }
        else
        {
            GameplayInputState playerInput = _input.SampleGameplayInput(_settings, _playfield, screenW, screenH);
            if (_isAutopilot && _autoplay is not null)
            {
                GameplayInputState ap = _autoplay.Sample(currentTimeMs, _session.ObjectStates);
                input = new GameplayInputState(ap.CursorPlayfieldPos, playerInput.PressEventsThisFrame, playerInput.AnyHoldActive);
                _activeCursorScreenPos = _playfield.PlayfieldToScreen(ap.CursorPlayfieldPos);
            }
            else if (_isRelax)
            {
                input = ComputeRelaxInput(currentTimeMs, playerInput.CursorPlayfieldPos);
                _activeCursorScreenPos = _input.VirtualCursorScreenPos;
            }
            else
            {
                input = playerInput;
                _activeCursorScreenPos = _input.VirtualCursorScreenPos;
            }

            _anyInputDown = input.AnyHoldActive || input.PressEventsThisFrame > 0;
            _cursorTrail.Push(_activeCursorScreenPos, _bgTimeSec);

            if (_replayRecorder is not null && !_session.IsFinished)
            {
                bool k1 = _input.GetChannel(InputChannelId.Key1).IsDown || (_isRelax && input.AnyHoldActive);
                bool k2 = _input.GetChannel(InputChannelId.Key2).IsDown;
                bool m1 = _input.GetChannel(InputChannelId.MouseLeft).IsDown;
                bool m2 = _input.GetChannel(InputChannelId.MouseRight).IsDown;
                _replayRecorder.Record(currentTimeMs, input.CursorPlayfieldPos, k1, k2, m1, m2);
            }
        }

        if (!_session.IsFinished)
        {
            _session.Update(currentTimeMs, input, _hitEvents);
            ProcessHitEventsAndStates(safeDtSec, currentTimeMs, input, _themes.Current);

            if (_session.IsFailed)
            {
                TriggerFail(currentTimeMs);
                return;
            }
        }
        else if (!_completedTriggered)
        {
            _finishOutroSec += safeDtSec;
            if (_finishOutroSec >= CompletionOutroSec)
            {
                CompleteAndTransitionToResults();
                return;
            }
        }

        UpdateAnimationsAndPools(safeDtSec, currentTimeMs);
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        EnsureViewportAndThemeSynced(screenW, screenH);

        // 1. Edge-to-edge full-screen backdrop (ZERO playfield border or frame!)
        float energy = ScreenUiHelper.ComputeSpectrumEnergy(_audio, _spectrumBars);
        ScreenUiHelper.DrawFullScreenBackdrop(
            _context.BlurredBackgroundTexture,
            _shaders,
            theme,
            (float)_bgTimeSec,
            energy,
            _settings.BackgroundDim,
            screenW,
            screenH);

        double tMs = _audio.Clock.CurrentTimeMs;

        // 1.5. Follow Points connecting consecutive notes in the same combo
        RenderFollowPoints(tMs, theme);

        // 2. Hit Objects in reverse start-time order so earliest/next object is always on top!
        for (int i = _sortedObjects.Length - 1; i >= 0; i--)
        {
            HitObject obj = _sortedObjects[i];
            ObjectRuntimeState state = _session.ObjectStates[i];

            if (obj is Spinner spinner)
            {
                RenderSpinner(spinner, state, tMs, theme);
                continue;
            }

            if (tMs < obj.StartTimeMs - _preemptMs)
                continue;

            if (state.IsCompleted && (tMs < state.CompletedTimeMs || tMs - state.CompletedTimeMs > HitFadeOutMs))
                continue;

            float fadeAlpha = ComputeObjectAlpha(obj.StartTimeMs, state, tMs);
            if (fadeAlpha <= 0.004f)
                continue;

            if (obj is HitCircle circle)
                RenderHitCircle(i, circle, state, tMs, fadeAlpha, theme);
            else if (obj is Slider slider)
                RenderSlider(i, slider, state, tMs, fadeAlpha, theme);
        }

        // 3. Feedback particles, judgment popups & flying red "X" miss indicators
        RenderParticles(theme);
        RenderJudgmentPopups(theme);
        _flyingMisses.Render(theme.IsLightMode);

        // 3.5. Flashlight (FL) dark radial spotlight centered on active cursor
        if (_isFlashlight && !_isPaused && !_isFailed)
            RenderFlashlightOverlay(_activeCursorScreenPos, screenW, screenH);

        // 4. Edge-pinned modern HUD (no playfield borders!)
        RenderHud(tMs, theme, screenW, screenH);

        // 5. Resume rewind indicator & Skip Intro button (> 5s lead-in before first note)
        if (!_isPaused && !_isFailed && _resumeTotalRewindMs > 1.0 && tMs < _resumeBannerUntilMs)
            RenderResumeCountdown(tMs, theme, screenW, screenH);

        if (CanSkipIntro(tMs, out double btnSkipTargetMs))
            RenderSkipIntroButton(screenW, screenH, theme, btnSkipTargetMs);

        // 6. Custom gameplay cursor (when not paused/failed) or modal overlays
        if (!_isPaused && !_isFailed)
        {
            _cursorTrail.Draw(
                _activeCursorScreenPos,
                _bgTimeSec,
                _settings.CursorSize,
                _settings.CursorTrailEnabled,
                theme,
                _skin,
                _anyInputDown);
        }
        else if (_isPaused)
        {
            _pauseOverlay.Render();
        }
        else if (_isFailed)
        {
            _failOverlay.Render();
        }
    }

    private void RestartTrack()
    {
        _session = new GameplaySession(_playableBeatmap, _noFailEnabled, _playbackRate, _activeMods, _autoplayEnabled);
        _hitEvents.Clear();
        Array.Clear(_wasCompleted);
        Array.Fill(_sliderFollowScales, 1.0f);
        Array.Clear(_particles);
        Array.Clear(_popups);
        Array.Clear(_errorTicks);

        _particleCursor = 0;
        _popupCursor = 0;
        _errorTickCursor = 0;
        _smoothedErrorMeanMs = 0f;
        _lastRelaxAutoHitIndex = -1;

        _isPaused = false;
        _isFailed = false;
        _completedTriggered = false;
        _introSkipped = false;
        _finishOutroSec = 0.0;
        _resumeBannerUntilMs = double.NegativeInfinity;
        _resumeTotalRewindMs = 0.0;
        _sliderSlideCooldownSec = 0.0;

        _smoothedHp = 100.0;
        _displayedScore = 0.0;
        _comboPopTimer = 0f;
        _lastObservedCombo = 0;
        _comboBurstTimer = 0f;
        _comboBurstVal = 0;
        _comboBurstText = string.Empty;

        _cachedScore = -1;
        _cachedAccBasis = -1;
        _cachedCombo = -1;
        _cachedCurSec = -1;
        _cachedTotalSec = -1;
        _cachedRpm = -1;
        _cachedBonusSpins = -1;
        Array.Fill(_cachedKeyCounts, -1);

        _cursorTrail.Reset();
        _flyingMisses.Clear();
        _autoplay?.Reset();
        _replayPlayer?.Reset();
        _replayRecorder?.Reset();
        _activeCursorScreenPos = _playfield.PlayfieldToScreen(new Vector2(256f, 192f));
        _anyInputDown = false;
        _input.Reset();
        Vector2 startPos = _input.IsInGameplayMode ? _input.VirtualCursorScreenPos : Raylib.GetMousePosition();
        _input.EnterGameplay(_settings, startPos);

        ApplyEffectiveAudioSettings();
        SyncApproachRate();
        _audio.StartGameplayTrack(_context.StereoPcm, _context.SampleRate, LeadInStartMs);
    }

    private void PauseGame()
    {
        _pauseTimeMs = _audio.Clock.CurrentTimeMs;
        _audio.PauseGameplay();
        _input.ExitGameplay();
        _isPaused = true;
        _pauseOverlay.Reset(_context.Metadata.Title, _context.Beatmap.Difficulty, ComputeProgress01(_pauseTimeMs));
    }

    private void BeginResumeFromPause()
    {
        _isPaused = false;
        _input.EnterGameplay(_settings, Raylib.GetMousePosition(), resetPressCounts: false);
        double maxRewind = Math.Max(0.0, _pauseTimeMs - LeadInStartMs * _playbackRate);
        double rewindMs = Math.Min(1000.0 * _playbackRate, maxRewind);
        _resumeBannerUntilMs = _pauseTimeMs;
        _resumeTotalRewindMs = rewindMs;
        _audio.ResumeGameplay(rewindMs);
    }

    private void TriggerFail(double currentTimeMs)
    {
        _isFailed = true;
        _audio.PauseGameplay();
        _input.ExitGameplay();
        _failOverlay.Reset(
            _context.Metadata.Title,
            _context.Beatmap.Difficulty,
            ComputeProgress01(currentTimeMs),
            _session.MaxCombo,
            _session.Accuracy);
    }

    private void ExitToMenu()
    {
        _audio.PauseGameplay();
        _audio.UnloadTrack();
        _input.ExitGameplay();
        _context.OnExitToMenu?.Invoke();
    }

    private void CompleteAndTransitionToResults()
    {
        _completedTriggered = true;
        _audio.PauseGameplay();
        _audio.UnloadTrack();
        _input.ExitGameplay();

        PlayScoreRecord record = _session.BuildScoreRecord();
        ReplayData? replayForWatch = _context.ReplayToPlay;
        if (_replayRecorder is not null)
        {
            replayForWatch = _replayRecorder.BuildReplay(
                _playableBeatmap.Id,
                _context.Metadata.SongId,
                _activeMods,
                _noFailEnabled,
                (float)_playbackRate,
                record);
            _context.OnReplayRecorded?.Invoke(replayForWatch);
        }

        if (!_isReplayPlayback && !ModHelper.IsUnranked(_activeMods, _autoplayEnabled))
            _context.OnCompleted?.Invoke(record);

        Action? watchReplayAction = replayForWatch is not null && replayForWatch.Frames.Count > 0
            ? () =>
            {
                if (_context.OnWatchReplay is not null)
                {
                    _context.OnWatchReplay(replayForWatch);
                }
                else
                {
                    var replayCtx = new GameplayContext
                    {
                        Metadata = _context.Metadata,
                        Beatmap = _context.Beatmap,
                        StereoPcm = _context.StereoPcm,
                        SampleRate = _context.SampleRate,
                        BlurredBackgroundTexture = _context.BlurredBackgroundTexture,
                        OnCompleted = _context.OnCompleted,
                        OnReplayRecorded = _context.OnReplayRecorded,
                        OnWatchReplay = _context.OnWatchReplay,
                        ReplayToPlay = replayForWatch,
                        OnExitToMenu = _context.OnExitToMenu,
                        OnOpenSettings = _context.OnOpenSettings
                    };
                    _screens.TransitionTo(new GameplayScreen(
                        replayCtx, _audio, _settings, _themes, _shaders, _fonts, _sliders, _cursorTrail, _input, _screens, _skin));
                }
            }
            : null;

        var results = new ResultsScreen(
            record,
            _context.Metadata,
            _playableBeatmap,
            _session.HitErrorsMs,
            _context.BlurredBackgroundTexture,
            _themes,
            _shaders,
            _fonts,
            _audio,
            _settings,
            onRetry: () => _screens.TransitionTo(new GameplayScreen(
                _context, _audio, _settings, _themes, _shaders, _fonts, _sliders, _cursorTrail, _input, _screens, _skin)),
            onBackToMenu: () => _context.OnExitToMenu?.Invoke(),
            onWatchReplay: watchReplayAction);

        _screens.TransitionTo(results);
    }

    private void ProcessHitEventsAndStates(double safeDtSec, double currentTimeMs, GameplayInputState input, UiTheme theme)
    {
        bool anySliderTracking = false;
        bool hasActiveNonSpinnerObject = false;
        bool hasActiveSpinner = false;
        _newlyCompletedCount = 0;

        for (int i = 0; i < _sortedObjects.Length; i++)
        {
            ObjectRuntimeState state = _session.ObjectStates[i];
            if (!state.IsCompleted)
            {
                HitObject activeObj = _sortedObjects[i];
                if (activeObj is Spinner sp)
                {
                    if (currentTimeMs >= sp.StartTimeMs && currentTimeMs <= sp.EndTimeMs)
                        hasActiveSpinner = true;
                }
                else if (currentTimeMs >= activeObj.StartTimeMs - _preemptMs && currentTimeMs <= activeObj.EndTimeMs + _w50)
                {
                    hasActiveNonSpinnerObject = true;
                }
            }

            if (_sortedObjects[i] is Slider)
            {
                if (state.SliderTracking && !state.IsCompleted)
                    anySliderTracking = true;

                float targetFollow = state.SliderTracking ? FollowExpandTarget : 1.0f;
                float blend = 1f - MathF.Exp((float)(-safeDtSec * 18.0));
                _sliderFollowScales[i] += (targetFollow - _sliderFollowScales[i]) * blend;
            }

            if (!_wasCompleted[i] && state.IsCompleted)
            {
                _wasCompleted[i] = true;
                if (_newlyCompletedCount < _newlyCompletedIndices.Length)
                    _newlyCompletedIndices[_newlyCompletedCount++] = i;

                HitObject obj = _sortedObjects[i];
                if ((obj is HitCircle || obj is Spinner) && state.FinalJudgment != HitJudgment.Miss)
                    _audio.Mixer.TriggerHitFlags(obj.HitSound);
            }
        }

        if (anySliderTracking)
        {
            _sliderSlideCooldownSec -= safeDtSec;
            if (_sliderSlideCooldownSec <= 0.0)
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.SliderSlide, 0.35f);
                _sliderSlideCooldownSec = 0.145;
            }
        }
        else
        {
            _sliderSlideCooldownSec = 0.0;
        }

        float missScale = Math.Clamp(_playfield.Scale / 2.0f, 0.65f, 1.45f);
        bool anyHitOrEvent = false;

        for (int i = 0; i < _hitEvents.Count; i++)
        {
            HitEvent ev = _hitEvents[i];
            anyHitOrEvent = true;

            if (ev.IsShake)
            {
                // Early click outside hit window (hitsound timing error on note) -> subtle flying red "X"
                _flyingMisses.Spawn(_playfield.PlayfieldToScreen(ev.Position), missScale * 0.80f);
                continue;
            }

            if (ev.IsSliderTick)
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.SliderTick);
                SpawnParticleBurst(ev.Position, theme.PrimaryAccent, 4);
            }
            else if (ev.IsSliderEdge)
            {
                _audio.Mixer.TriggerHitFlags(ev.Sound);
                SpawnParticleBurst(ev.Position, theme.SecondaryAccent, 6);
            }
            else if (ev.IsSpinnerBonus)
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.SpinnerBonus);
                SpawnParticleBurst(ev.Position, theme.PrimaryAccent, 10);
                SpawnJudgmentPopup(ev.Position + new Vector2(0f, -44f), "+1000", theme.PrimaryAccent);
            }
            else if (ev.Judgment == HitJudgment.None && !ev.IsComboBreak)
            {
                // Slider head hit
                _audio.Mixer.TriggerHitFlags(ev.Sound);
                PushErrorTick(ev.HitErrorMs);
                SpawnParticleBurst(ev.Position, theme.PrimaryAccent, 8);
            }
            else if (ev.Judgment == HitJudgment.None && ev.IsComboBreak)
            {
                // Slider break event (missed head/tick/repeat) -> flying red "X" at break point
                _flyingMisses.Spawn(_playfield.PlayfieldToScreen(ev.Position), missScale * 0.95f);
            }
            else
            {
                if (ev.Judgment != HitJudgment.Miss && IsNewlyCompletedCircleAt(ev.Position))
                    PushErrorTick(ev.HitErrorMs);

                switch (ev.Judgment)
                {
                    case HitJudgment.Hit300:
                        Color c300 = theme.IsLightMode ? theme.PrimaryAccent : new Color(0x66, 0xCC, 0xFF, 255);
                        if (theme.Id == VisualThemeId.MonochromeDark) c300 = Color.White;
                        SpawnParticleBurst(ev.Position, c300, 12);
                        SpawnJudgmentPopup(ev.Position, "300", "GREAT", c300);
                        break;

                    case HitJudgment.Hit100:
                        Color c100 = theme.IsLightMode ? theme.SecondaryAccent : new Color(52, 211, 153, 255);
                        if (theme.Id == VisualThemeId.MonochromeDark) c100 = new Color(203, 213, 225, 255);
                        SpawnParticleBurst(ev.Position, c100, 6);
                        SpawnJudgmentPopup(ev.Position, "100", "OK", c100);
                        break;

                    case HitJudgment.Hit50:
                        Color c50 = theme.IsLightMode ? new Color(180, 120, 10, 255) : new Color(0xFF, 0xCC, 0x22, 255);
                        if (theme.Id == VisualThemeId.MonochromeDark) c50 = new Color(148, 163, 184, 255);
                        SpawnJudgmentPopup(ev.Position, "50", "MEH", c50);
                        break;

                    case HitJudgment.Miss:
                        Color cMiss = theme.IsLightMode ? new Color(185, 28, 28, 255) : FlyingMissXPool.VibrantRed;
                        SpawnJudgmentPopup(ev.Position, "MISS", string.Empty, cMiss);
                        _flyingMisses.Spawn(_playfield.PlayfieldToScreen(ev.Position), missScale);
                        break;
                }
            }

            if (ev.IsComboBreak)
                _audio.Mixer.TriggerHitsound(SoundEffectId.ComboBreak);

            if (ev.IsComboBurst && _session.Combo > 0)
            {
                _comboBurstTimer = 1.6f;
                if (_session.Combo != _comboBurstVal)
                {
                    _comboBurstVal = _session.Combo;
                    _comboBurstText = $"{_comboBurstVal}x COMBO!";
                }
            }
        }

        // Empty off-beat click during active notes (no hit/tick/shake registered) -> spawn subtle flying "X" at cursor
        if (input.PressEventsThisFrame > 0 && !anyHitOrEvent && currentTimeMs >= 0.0 && hasActiveNonSpinnerObject && !hasActiveSpinner)
        {
            _flyingMisses.Spawn(_input.VirtualCursorScreenPos, missScale * 0.70f);
        }

        if (_session.Combo > _lastObservedCombo)
            _comboPopTimer = 0.22f;
        _lastObservedCombo = _session.Combo;
    }

    private bool IsNewlyCompletedCircleAt(Vector2 eventPos)
    {
        for (int i = 0; i < _newlyCompletedCount; i++)
        {
            HitObject obj = _sortedObjects[_newlyCompletedIndices[i]];
            if (obj is HitCircle circle && Vector2.DistanceSquared(circle.Position, eventPos) < 0.01f)
                return true;
        }
        return false;
    }

    private void EnsureViewportAndThemeSynced(int screenW, int screenH)
    {
        if (screenW != _lastScreenW || screenH != _lastScreenH)
        {
            _lastScreenW = screenW;
            _lastScreenH = screenH;
            _playfield = PlayfieldTransform.Create(screenW, screenH);
            _sliders.InvalidateAll();
        }

        if (_themes.Current.Id != _lastThemeId)
        {
            _lastThemeId = _themes.Current.Id;
            _sliders.InvalidateAll();
        }
    }

    private void UpdateAnimationsAndPools(double safeDtSec, double currentTimeMs)
    {
        float dt = (float)safeDtSec;

        double hpBlend = 1.0 - Math.Exp(-safeDtSec * 14.0);
        _smoothedHp += (_session.CurrentHp - _smoothedHp) * hpBlend;

        double scoreBlend = 1.0 - Math.Exp(-safeDtSec * 18.0);
        _displayedScore += (_session.Score - _displayedScore) * scoreBlend;
        if (Math.Abs(_session.Score - _displayedScore) < 0.8)
            _displayedScore = _session.Score;

        if (_comboPopTimer > 0f)
            _comboPopTimer = Math.Max(0f, _comboPopTimer - dt);

        if (_comboBurstTimer > 0f)
            _comboBurstTimer = Math.Max(0f, _comboBurstTimer - dt);

        for (int i = 0; i < ParticlePoolSize; i++)
        {
            ref Particle p = ref _particles[i];
            if (!p.Active)
                continue;

            p.LifeSec += dt;
            if (p.LifeSec >= p.MaxLifeSec)
            {
                p.Active = false;
                continue;
            }

            p.ScreenPos += p.Velocity * dt;
            p.Velocity *= MathF.Exp(-dt * 4.5f);
        }

        for (int i = 0; i < PopupPoolSize; i++)
        {
            ref JudgmentPopup pop = ref _popups[i];
            if (!pop.Active)
                continue;

            pop.AgeSec += dt;
            if (pop.AgeSec >= pop.DurationSec)
                pop.Active = false;
        }

        for (int i = 0; i < ErrorTickPoolSize; i++)
        {
            ref ErrorTick tick = ref _errorTicks[i];
            if (!tick.Active)
                continue;

            tick.AgeSec += dt;
            if (tick.AgeSec >= ErrorTickLifetimeSec)
                tick.Active = false;
        }

        _flyingMisses.Update(dt);

        _ = currentTimeMs;
    }

    private void RenderHitCircle(int index, HitCircle circle, ObjectRuntimeState state, double tMs, float fadeAlpha, UiTheme theme)
    {
        float shakeOsu = ComputeShakeOffsetOsu(state, tMs);
        float hitScale = 1f;
        if (state.IsCompleted)
        {
            float burstT = (float)Math.Clamp((tMs - state.CompletedTimeMs) / HitFadeOutMs, 0.0, 1.0);
            hitScale = state.FinalJudgment == HitJudgment.Miss
                ? 1f - 0.18f * burstT
                : 1f + 0.34f * (1f - (1f - burstT) * (1f - burstT));
        }

        Vector2 screenPos = _playfield.PlayfieldToScreen(circle.Position + new Vector2(shakeOsu, 0f));
        float screenRadius = _playfield.ScaleLength(_circleRadius) * hitScale;
        Color comboColor = state.IsCompleted && state.FinalJudgment == HitJudgment.Miss
            ? (theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(225, 29, 72, 255))
            : (_skin is not null ? _skin.GetComboColor(circle.ComboColorIndex, theme) : theme.GetComboColor(circle.ComboColorIndex));

        DrawHitCircleWithNumber(
            screenPos,
            screenRadius,
            comboColor,
            circle.ComboNumber,
            drawNumber: !state.IsCompleted || state.FinalJudgment != HitJudgment.Miss,
            fadeAlpha,
            theme);

        if (!state.IsCompleted && tMs <= circle.StartTimeMs + _w50 && (!_isHidden || index == 0))
            DrawApproachCircle(screenPos, circle.StartTimeMs, tMs, comboColor, fadeAlpha, theme);
    }

    private void RenderSlider(int index, Slider slider, ObjectRuntimeState state, double tMs, float fadeAlpha, UiTheme theme)
    {
        SliderCurve? curve = state.Curve;
        if (curve is null)
            return;

        Color comboColor = _skin is not null ? _skin.GetComboColor(slider.ComboColorIndex, theme) : theme.GetComboColor(slider.ComboColorIndex);
        Color bodyColor = _skin is not null ? _skin.GetSliderBodyColor(comboColor) : comboColor;
        Color? borderOverride = _skin?.GetSliderBorderOverride();

        // SliderRenderer builds an offscreen FBO on cache miss; snaking animates during initial fade-in.
        float snake01 = state.IsCompleted
            ? 1f
            : (float)Math.Clamp((tMs - (slider.StartTimeMs - _preemptMs)) / Math.Max(1.0, _fadeInMs * 0.85), 0.0, 1.0);
        _sliders.DrawSlider(slider, curve, _playfield, _circleRadius, bodyColor, theme, fadeAlpha, borderOverride, snake01);

        double totalDuration = Math.Max(1.0, slider.EndTimeMs - slider.StartTimeMs);
        int repeats = Math.Max(1, slider.Repeats);

        // Slider ticks for current active pass
        if (!state.IsCompleted && slider.TickTimesMs.Count > 0)
        {
            double spanProgress = Math.Clamp((tMs - slider.StartTimeMs) / totalDuration, 0.0, 0.9999);
            int activeSpan = (int)Math.Floor(spanProgress * repeats);

            for (int tIdx = state.NextTickIndex; tIdx < slider.TickTimesMs.Count; tIdx++)
            {
                double tickTime = slider.TickTimesMs[tIdx];
                double tickSpanT = Math.Clamp((tickTime - slider.StartTimeMs) / totalDuration, 0.0, 0.9999);
                int tickSpan = (int)Math.Floor(tickSpanT * repeats);
                if (tickSpan != activeSpan)
                    continue;

                Vector2 tickScreen = _playfield.PlayfieldToScreen(curve.PositionAtSpanProgress(tickSpanT, repeats));
                if (_skin?.SliderScorePoint is SkinSprite tickSp && tickSp.IsLoaded && !tickSp.IsBlank)
                {
                    float tickScale = _playfield.ScaleLength(_circleRadius) / 64f;
                    _skin.DrawSpriteCentered(tickSp, tickScreen, tickSp.LogicalWidth * tickScale, tickSp.LogicalHeight * tickScale, 0f, UiTheme.WithAlpha(Color.White, fadeAlpha));
                }
                else
                {
                    float dotR = MathF.Max(3.5f, _playfield.ScaleLength(4.8f));
                    Color ringCol = theme.IsLightMode
                        ? UiTheme.WithAlpha(Color.White, fadeAlpha * 0.9f)
                        : UiTheme.WithAlpha(Color.Black, fadeAlpha * 0.6f);
                    Raylib.DrawCircleV(tickScreen, dotR + 1.5f, ringCol);
                    Raylib.DrawCircleV(tickScreen, dotR, UiTheme.WithAlpha(Color.White, fadeAlpha * 0.92f));
                }
            }
        }

        // Repeat arrow at next turnaround endpoint
        if (!state.IsCompleted && repeats > 1)
        {
            int nextRepeat = state.CompletedRepeats + 1;
            if (nextRepeat < repeats)
            {
                bool atTailEnd = (nextRepeat & 1) == 1;
                Vector2 anchorOsu = curve.PositionAtProgress(atTailEnd ? 1.0 : 0.0);
                Vector2 dirTargetOsu = curve.PositionAtProgress(atTailEnd ? 0.92 : 0.08);
                Vector2 anchorScreen = _playfield.PlayfieldToScreen(anchorOsu);
                Vector2 dirScreen = _playfield.PlayfieldToScreen(dirTargetOsu) - anchorScreen;
                DrawRepeatArrow(anchorScreen, dirScreen, fadeAlpha, theme);
            }
        }

        // Slider head circle (before head hit/miss)
        if (!state.IsCompleted && !state.IsHeadHit && !state.IsHeadMissed)
        {
            float shakeOsu = ComputeShakeOffsetOsu(state, tMs);
            Vector2 headScreen = _playfield.PlayfieldToScreen(curve.PositionAtProgress(0.0) + new Vector2(shakeOsu, 0f));
            float headRadius = _playfield.ScaleLength(_circleRadius);
            DrawHitCircleWithNumber(headScreen, headRadius, comboColor, slider.ComboNumber, drawNumber: true, fadeAlpha, theme);

            if (tMs <= slider.StartTimeMs + _w50 && (!_isHidden || index == 0))
                DrawApproachCircle(headScreen, slider.StartTimeMs, tMs, comboColor, fadeAlpha, theme);
        }

        // Slider Ball & Follow Circle while active
        if (!state.IsCompleted && tMs >= slider.StartTimeMs)
        {
            Vector2 ballScreen = _playfield.PlayfieldToScreen(state.SliderBallPos);
            float ballRadius = _playfield.ScaleLength(_circleRadius * 0.88f);
            float followScale = _sliderFollowScales[index];

            if (followScale > 1.02f || state.SliderTracking)
            {
                float followRadius = _playfield.ScaleLength(_circleRadius) * followScale;
                if (_skin?.SliderFollowCircle is SkinSprite followSp && followSp.IsLoaded && !followSp.IsBlank)
                {
                    float followDiam = followRadius * 2f;
                    _skin.DrawSpriteCentered(followSp, ballScreen, followDiam, followDiam, 0f, UiTheme.WithAlpha(Color.White, fadeAlpha * (state.SliderTracking ? 0.96f : 0.45f)));
                }
                else
                {
                    Color followCol = state.SliderTracking ? theme.PrimaryAccent : comboColor;
                    DrawSdfRing(ballScreen, followRadius, 0.036f, followCol, fadeAlpha * (state.SliderTracking ? 0.92f : 0.45f), theme);
                }
            }

            if (_skin?.SliderBall is SkinSprite ballSp && ballSp.IsLoaded && !ballSp.IsBlank)
            {
                float ballDiam = _playfield.ScaleLength(_circleRadius) * 2f;
                _skin.DrawSpriteCentered(ballSp, ballScreen, ballDiam, ballDiam, 0f, UiTheme.WithAlpha(Color.White, fadeAlpha));
            }
            else if (theme.Id == VisualThemeId.MonochromeDark)
            {
                DrawSdfHitCircle(ballScreen, ballRadius, new Color(14, 16, 22, 255), fadeAlpha, theme);
                Raylib.DrawCircleV(ballScreen, ballRadius * 0.44f, UiTheme.WithAlpha(new Color(12, 14, 18, 255), fadeAlpha * 0.92f));
            }
            else
            {
                Color ballFill = theme.IsLightMode ? theme.PrimaryAccent : Color.White;
                DrawSdfHitCircle(ballScreen, ballRadius, UiTheme.LerpColor(comboColor, ballFill, 0.35f), fadeAlpha, theme);
            }
        }
    }

    private void DrawHitCircleWithNumber(
        Vector2 screenPos,
        float radius,
        Color comboColor,
        int comboNumber,
        bool drawNumber,
        float fadeAlpha,
        UiTheme theme)
    {
        if (_skin?.HitCircle is SkinSprite hc && hc.IsLoaded)
        {
            float diam = radius * 2f;
            _skin.DrawSpriteCentered(hc, screenPos, diam, diam, 0f, UiTheme.WithAlpha(comboColor, fadeAlpha));

            bool overlayAbove = _skin.ActiveIni.HitCircleOverlayAboveNumber;
            if (!overlayAbove && _skin.HitCircleOverlay is SkinSprite ovBelow && ovBelow.IsLoaded)
                _skin.DrawSpriteCentered(ovBelow, screenPos, diam, diam, 0f, UiTheme.WithAlpha(Color.White, fadeAlpha));

            if (drawNumber)
                DrawComboNumber(screenPos, radius, comboNumber, fadeAlpha, theme);

            if (overlayAbove && _skin.HitCircleOverlay is SkinSprite ovAbove && ovAbove.IsLoaded)
                _skin.DrawSpriteCentered(ovAbove, screenPos, diam, diam, 0f, UiTheme.WithAlpha(Color.White, fadeAlpha));
            return;
        }

        DrawSdfHitCircle(screenPos, radius, comboColor, fadeAlpha, theme);
        if (drawNumber)
            DrawComboNumber(screenPos, radius, comboNumber, fadeAlpha, theme);
    }

    private void DrawComboNumber(Vector2 screenPos, float radius, int comboNumber, float fadeAlpha, UiTheme theme)
    {
        if (_skin is not null && _skin.TryDrawComboNumber(screenPos, radius, comboNumber, fadeAlpha))
            return;

        int fontSize = Math.Clamp((int)MathF.Round(radius * 0.84f), 14, 72);
        string numText = GetComboNumberString(comboNumber);
        if (theme.Id == VisualThemeId.MonochromeDark)
        {
            Color haloColor = UiTheme.WithAlpha(Color.White, fadeAlpha * 0.35f);
            Color inkColor = UiTheme.WithAlpha(new Color(12, 14, 18, 255), fadeAlpha);
            _fonts.DrawTextCentered(numText, screenPos + new Vector2(0f, 1.0f), fontSize, haloColor, bold: true);
            _fonts.DrawTextCentered(numText, screenPos, fontSize, inkColor, bold: true);
            return;
        }

        Color numColor = UiTheme.WithAlpha(Color.White, fadeAlpha);
        Color shadowColor = UiTheme.WithAlpha(Color.Black, fadeAlpha * 0.55f);
        _fonts.DrawTextCentered(numText, screenPos + new Vector2(0f, 1.5f), fontSize, shadowColor, bold: true);
        _fonts.DrawTextCentered(numText, screenPos, fontSize, numColor, bold: true);
    }

    private void RenderSpinner(Spinner spinner, ObjectRuntimeState state, double tMs, UiTheme theme)
    {
        if (tMs < spinner.StartTimeMs - Math.Min(_preemptMs, 450.0))
            return;

        if (state.IsCompleted && (tMs < state.CompletedTimeMs || tMs - state.CompletedTimeMs > HitFadeOutMs))
            return;

        float fadeAlpha;
        if (state.IsCompleted)
        {
            fadeAlpha = 1f - (float)Math.Clamp((tMs - state.CompletedTimeMs) / HitFadeOutMs, 0.0, 1.0);
        }
        else if (tMs < spinner.StartTimeMs)
        {
            double lead = Math.Min(_preemptMs, 450.0);
            fadeAlpha = (float)Math.Clamp((tMs - (spinner.StartTimeMs - lead)) / Math.Max(1.0, lead), 0.0, 1.0);
        }
        else
        {
            fadeAlpha = 1f;
        }

        if (fadeAlpha <= 0.004f)
            return;

        Vector2 center = _playfield.PlayfieldToScreen(SpinnerCenter);
        float maxRadius = _playfield.ScaleLength(154f);
        float progress01 = (float)Math.Clamp(state.SpinnerProgress01, 0.0, 1.0);
        double durationMs = Math.Max(1.0, spinner.EndTimeMs - spinner.StartTimeMs);
        float timeRemaining01 = (float)Math.Clamp((spinner.EndTimeMs - tMs) / durationMs, 0.0, 1.0);

        // Outer countdown ring
        Raylib.DrawRing(
            center,
            maxRadius + 8f,
            maxRadius + 12f,
            -90f,
            -90f + 360f * timeRemaining01,
            64,
            UiTheme.WithAlpha(theme.TextMuted, 0.45f * fadeAlpha));

        // Base ring track
        Raylib.DrawRing(
            center,
            maxRadius - 10f,
            maxRadius,
            0f,
            360f,
            64,
            UiTheme.WithAlpha(theme.PanelBorder, 0.38f * fadeAlpha));

        // Progress fill arc
        Color progCol = progress01 >= 1f
            ? theme.SecondaryAccent
            : UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, progress01);

        if (progress01 > 0.005f)
        {
            Raylib.DrawRing(
                center,
                maxRadius - 11f,
                maxRadius + 1f,
                -90f,
                -90f + 360f * progress01,
                64,
                UiTheme.WithAlpha(progCol, fadeAlpha));
        }

        // Rotating geometric spokes driven by SpinnerTotalAngleRad
        float rotDeg = (float)(state.SpinnerTotalAngleRad * 180.0 / Math.PI);
        float innerR = maxRadius * (0.34f + 0.48f * progress01);
        Color spokeCol = UiTheme.WithAlpha(progCol, 0.65f * fadeAlpha);
        for (int s = 0; s < 6; s++)
        {
            float rad = (rotDeg + s * 60f) * (MathF.PI / 180f);
            Vector2 dir = new(MathF.Cos(rad), MathF.Sin(rad));
            Raylib.DrawLineEx(center + dir * 24f, center + dir * innerR, 2.2f, spokeCol);
        }

        Raylib.DrawPolyLinesEx(center, 6, innerR, rotDeg, 2.0f, UiTheme.WithAlpha(theme.TextPrimary, 0.72f * fadeAlpha));

        // Central hub
        DrawSdfHitCircle(center, _playfield.ScaleLength(26f), progCol, fadeAlpha, theme);

        // Live RPM & bonus readout
        int rpm = Math.Max(0, (int)Math.Round(state.SpinnerRpm));
        if (rpm != _cachedRpm)
        {
            _cachedRpm = rpm;
            _cachedRpmStr = $"{rpm} RPM";
        }

        _fonts.DrawTextCentered(
            _cachedRpmStr,
            center + new Vector2(0f, maxRadius + 28f),
            20,
            UiTheme.WithAlpha(theme.TextPrimary, fadeAlpha),
            bold: true);

        if (state.SpinnerBonusSpins > 0)
        {
            if (state.SpinnerBonusSpins != _cachedBonusSpins)
            {
                _cachedBonusSpins = state.SpinnerBonusSpins;
                _cachedBonusStr = _cachedBonusSpins == 1 ? "+1000" : $"+1000 x{_cachedBonusSpins}";
            }

            _fonts.DrawTextCentered(
                _cachedBonusStr,
                center + new Vector2(0f, -maxRadius - 24f),
                22,
                UiTheme.WithAlpha(theme.SecondaryAccent, fadeAlpha),
                bold: true);
        }
        else
        {
            string prompt = progress01 >= 1f ? "COMPLETO!" : "GIRE!";
            _fonts.DrawTextCentered(
                prompt,
                center + new Vector2(0f, -maxRadius - 24f),
                18,
                UiTheme.WithAlpha(progress01 >= 1f ? theme.SecondaryAccent : theme.TextPrimary, fadeAlpha),
                bold: true);
        }
    }

    private void DrawSdfHitCircle(Vector2 screenPos, float radius, Color fillColor, float alpha, UiTheme theme)
    {
        if (radius <= 0.5f || alpha <= 0.004f)
            return;

        Color borderColor = theme.IsLightMode ? new Color(248, 250, 252, 255) : Color.White;
        if (Raylib.IsShaderValid(_shaders.SdfCircleShader))
        {
            _shaders.SetSdfCircleUniforms(theme.CircleGlowStrength, theme.IsGlossyAero, borderColor, ShaderLibrary.SdfCircleRadiusNorm);
            float quad = radius * 2f * ShaderLibrary.SdfCircleQuadScale;
            Raylib.BeginShaderMode(_shaders.SdfCircleShader);
            Raylib.DrawTexturePro(
                _shaders.WhiteTexture,
                new Rectangle(0f, 0f, 1f, 1f),
                new Rectangle(screenPos.X, screenPos.Y, quad, quad),
                new Vector2(quad * 0.5f, quad * 0.5f),
                0f,
                UiTheme.WithAlpha(fillColor, alpha));
            Raylib.EndShaderMode();
        }
        else
        {
            Raylib.DrawCircleV(screenPos, radius, UiTheme.WithAlpha(fillColor, alpha));
            Raylib.DrawRing(screenPos, radius * 0.87f, radius, 0f, 360f, 32, UiTheme.WithAlpha(borderColor, alpha));
        }
    }

    private void DrawApproachCircle(Vector2 screenPos, double startTimeMs, double tMs, Color color, float fadeAlpha, UiTheme theme)
    {
        float approachScale = DifficultyMetrics.ApproachCircleScale(startTimeMs, tMs, _preemptMs);
        float approachAlpha = DifficultyMetrics.ApproachCircleAlpha(startTimeMs, tMs, _preemptMs, _fadeInMs, _w50);
        if (approachAlpha <= 0.004f)
            return;

        // Close cleanly onto the exact outer rim of the inner hit circle at scale == 1.0x (hit time)
        float innerRadiusPx = _playfield.ScaleLength(_circleRadius);
        float ringRadius = innerRadiusPx * approachScale;

        if (_skin?.ApproachCircle is SkinSprite ac && ac.IsLoaded)
        {
            float diam = ringRadius * 2f;
            _skin.DrawSpriteCentered(ac, screenPos, diam, diam, 0f, UiTheme.WithAlpha(color, approachAlpha));
            return;
        }

        // Keep visual stroke thickness consistent in screen pixels as the ring shrinks from 4.0x to 1.0x
        float normThickness = Math.Clamp(0.068f / MathF.Max(1.0f, approachScale), 0.016f, 0.068f);
        DrawSdfRing(screenPos, ringRadius, normThickness, color, approachAlpha, theme);
        _ = fadeAlpha;
    }

    private void DrawSdfRing(Vector2 screenPos, float radius, float thickness, Color color, float alpha, UiTheme theme)
    {
        if (radius <= 0.5f || alpha <= 0.004f)
            return;

        if (Raylib.IsShaderValid(_shaders.SdfRingShader))
        {
            _shaders.SetSdfRingUniforms(thickness, theme.CircleGlowStrength * 0.72f, ShaderLibrary.SdfRingRadiusNorm);
            float quad = radius * 2f * ShaderLibrary.SdfRingQuadScale;
            Raylib.BeginShaderMode(_shaders.SdfRingShader);
            Raylib.DrawTexturePro(
                _shaders.WhiteTexture,
                new Rectangle(0f, 0f, 1f, 1f),
                new Rectangle(screenPos.X, screenPos.Y, quad, quad),
                new Vector2(quad * 0.5f, quad * 0.5f),
                0f,
                UiTheme.WithAlpha(color, alpha));
            Raylib.EndShaderMode();
        }
        else
        {
            Raylib.DrawRing(screenPos, radius - 2.5f, radius, 0f, 360f, 40, UiTheme.WithAlpha(color, alpha));
        }
    }

    private void DrawRepeatArrow(Vector2 anchorScreen, Vector2 dirScreen, float fadeAlpha, UiTheme theme)
    {
        float len = dirScreen.Length();
        Vector2 forward = len > 1e-3f ? dirScreen / len : new Vector2(1f, 0f);
        Vector2 perp = new(-forward.Y, forward.X);

        float pulse = 1f + 0.14f * MathF.Sin((float)_bgTimeSec * 13.4f);

        if (_skin?.ReverseArrow is SkinSprite rev && rev.IsLoaded && !rev.IsBlank)
        {
            float angleDeg = MathF.Atan2(forward.Y, forward.X) * (180f / MathF.PI);
            float scale = (_playfield.ScaleLength(_circleRadius) / 64f) * pulse;
            _skin.DrawSpriteCentered(rev, anchorScreen, rev.LogicalWidth * scale, rev.LogicalHeight * scale, angleDeg, UiTheme.WithAlpha(Color.White, fadeAlpha));
            return;
        }

        float size = _playfield.ScaleLength(12f) * pulse;

        Vector2 tip = anchorScreen + forward * (size * 0.65f);
        Vector2 wingA = anchorScreen - forward * (size * 0.45f) + perp * (size * 0.72f);
        Vector2 wingB = anchorScreen - forward * (size * 0.45f) - perp * (size * 0.72f);

        if (theme.Id == VisualThemeId.MonochromeDark)
        {
            Color outlineCol = UiTheme.WithAlpha(new Color(248, 250, 252, 255), fadeAlpha * 0.72f);
            Color inkCol = UiTheme.WithAlpha(new Color(12, 14, 18, 255), fadeAlpha * 0.96f);
            Raylib.DrawLineEx(wingA, tip, 5.2f, outlineCol);
            Raylib.DrawLineEx(wingB, tip, 5.2f, outlineCol);
            Raylib.DrawLineEx(wingA, tip, 3.0f, inkCol);
            Raylib.DrawLineEx(wingB, tip, 3.0f, inkCol);
            return;
        }

        Color arrowCol = UiTheme.WithAlpha(Color.White, fadeAlpha * 0.95f);
        Raylib.DrawLineEx(wingA, tip, 3.2f, arrowCol);
        Raylib.DrawLineEx(wingB, tip, 3.2f, arrowCol);
    }

    private void RenderParticles(UiTheme theme)
    {
        bool additive = !theme.IsLightMode;
        if (additive)
            Raylib.BeginBlendMode(BlendMode.Additive);

        for (int i = 0; i < ParticlePoolSize; i++)
        {
            ref readonly Particle p = ref _particles[i];
            if (!p.Active)
                continue;

            float life01 = 1f - Math.Clamp(p.LifeSec / p.MaxLifeSec, 0f, 1f);
            float eased = life01 * life01;
            Raylib.DrawCircleV(p.ScreenPos, p.Size * (0.45f + 0.55f * life01), UiTheme.WithAlpha(p.Color, eased * 0.85f));
        }

        if (additive)
            Raylib.EndBlendMode();
    }

    private void RenderJudgmentPopups(UiTheme theme)
    {
        for (int i = 0; i < PopupPoolSize; i++)
        {
            ref readonly JudgmentPopup pop = ref _popups[i];
            if (!pop.Active)
                continue;

            float t = Math.Clamp(pop.AgeSec / pop.DurationSec, 0f, 1f);
            float alpha = t < 0.62f ? 1f : 1f - (t - 0.62f) / 0.38f;
            float popIn = UiMotion.OutQuint(MathF.Min(1f, t * 4.0f));
            float scale = pop.Label == "MISS"
                ? 1.18f - 0.14f * popIn
                : 0.78f + 0.34f * popIn;
            Vector2 pos = pop.ScreenPos + new Vector2(0f, pop.Label == "MISS" ? 12f * t : -18f * UiMotion.OutQuint(t));

            SkinSprite? judgeSprite = pop.Label switch
            {
                "300" => _skin?.Hit300,
                "100" => _skin?.Hit100,
                "50" => _skin?.Hit50,
                "MISS" => _skin?.Hit0,
                _ => null
            };
            if (judgeSprite is SkinSprite jsp && jsp.IsLoaded)
            {
                if (!jsp.IsBlank)
                {
                    float jScale = (_playfield.ScaleLength(_circleRadius) / 64f) * 0.92f * scale;
                    _skin!.DrawSpriteCentered(jsp, pos, jsp.LogicalWidth * jScale, jsp.LogicalHeight * jScale, 0f, UiTheme.WithAlpha(Color.White, alpha));
                }
                continue;
            }

            int fontSize = Math.Clamp((int)MathF.Round(24f * scale), 15, 36);

            if (!theme.IsLightMode)
                _fonts.DrawTextCentered(pop.Label, pos + new Vector2(0f, 1.5f), fontSize, new Color((byte)0, (byte)0, (byte)0, (byte)(155 * alpha)), bold: true);

            _fonts.DrawTextCentered(pop.Label, pos, fontSize, UiTheme.WithAlpha(pop.Color, alpha), bold: true);

            if (!string.IsNullOrEmpty(pop.SubLabel))
            {
                Vector2 subPos = pos + new Vector2(0f, fontSize * 0.66f);
                if (!theme.IsLightMode)
                    _fonts.DrawTextCentered(pop.SubLabel, subPos + new Vector2(0f, 1f), 11, new Color((byte)0, (byte)0, (byte)0, (byte)(130 * alpha)), bold: true);
                _fonts.DrawTextCentered(pop.SubLabel, subPos, 11, UiTheme.WithAlpha(pop.Color, alpha * 0.88f), bold: true);
            }
        }
    }

    private void RenderHud(double tMs, UiTheme theme, int screenW, int screenH)
    {
        // 1. Top-Left: Pulsing Heart/Pulse Icon + Smooth HP Bar
        float hpY = 18f;
        float hpBarW = Math.Clamp(screenW * 0.24f, 210f, 320f);
        float hpBarH = 18f;
        float hpRatio = (float)Math.Clamp(_smoothedHp / 100.0, 0.0, 1.0);
        bool lowHp = _smoothedHp < 25.0;
        float warnPulse = lowHp ? (0.55f + 0.45f * MathF.Sin((float)_bgTimeSec * 12f)) : 0f;

        Color hpTrackCol = theme.PanelFill;
        Color hpFillCol = lowHp
            ? UiTheme.LerpColor(new Color(244, 63, 94, 255), new Color(251, 113, 133, 255), warnPulse)
            : UiTheme.LerpColor(theme.SecondaryAccent, theme.PrimaryAccent, hpRatio);

        // Pulsing heart + pulse ring beside HP bar
        Vector2 heartCenter = new(27f, hpY + hpBarH * 0.5f);
        float beatFreq = lowHp ? 11.5f : 5.2f;
        float beatWave = MathF.Max(0f, MathF.Sin((float)_bgTimeSec * beatFreq));
        float beatPop = beatWave * beatWave;
        float heartScale = 1f + beatPop * (lowHp ? 0.24f : 0.11f);
        float hr = 5.0f * heartScale;
        Color heartColor = lowHp
            ? hpFillCol
            : UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, 0.35f);

        if (!theme.IsLightMode)
            Raylib.DrawCircleV(heartCenter, hr * (1.85f + 0.35f * beatPop), UiTheme.WithAlpha(heartColor, 0.18f + 0.14f * beatPop));

        Raylib.DrawCircleV(heartCenter + new Vector2(-hr * 0.54f, -hr * 0.25f), hr * 0.62f, heartColor);
        Raylib.DrawCircleV(heartCenter + new Vector2(hr * 0.54f, -hr * 0.25f), hr * 0.62f, heartColor);
        // Visual CCW winding for Raylib 2D screen space (+Y down)
        Raylib.DrawTriangle(
            heartCenter + new Vector2(-hr * 1.12f, -hr * 0.05f),
            heartCenter + new Vector2(0f, hr * 1.12f),
            heartCenter + new Vector2(hr * 1.12f, -hr * 0.05f),
            heartColor);

        float hpX = 46f;
        float sleekHpH = 14f;
        float sleekHpY = hpY + 2f;
        Raylib.DrawRectangleRounded(new Rectangle(hpX, sleekHpY, hpBarW, sleekHpH), 0.5f, 8, UiTheme.WithAlpha(hpTrackCol, 0.85f));
        if (hpRatio > 0.01f)
        {
            float fillW = Math.Max(sleekHpH, hpBarW * hpRatio);
            if (!theme.IsLightMode)
            {
                Raylib.DrawRectangleRounded(
                    new Rectangle(hpX - 2f, sleekHpY - 2f, fillW + 4f, sleekHpH + 4f),
                    0.5f,
                    8,
                    UiTheme.WithAlpha(hpFillCol, lowHp ? 0.34f : 0.22f));
            }
            Raylib.DrawRectangleRounded(new Rectangle(hpX, sleekHpY, fillW, sleekHpH), 0.5f, 8, hpFillCol);
            Raylib.DrawRectangleGradientV(
                (int)MathF.Round(hpX + 4f),
                (int)MathF.Round(sleekHpY + 1f),
                Math.Max(1, (int)MathF.Round(fillW - 8f)),
                Math.Max(1, (int)MathF.Round(sleekHpH * 0.52f)),
                new Color(255, 255, 255, 72),
                new Color(255, 255, 255, 0));
        }
        Raylib.DrawRectangleRoundedLinesEx(
            new Rectangle(hpX, sleekHpY, hpBarW, sleekHpH),
            0.5f,
            8,
            1.15f,
            lowHp ? UiTheme.WithAlpha(new Color(244, 63, 94, 255), 0.9f) : UiTheme.WithAlpha(theme.PanelBorder, 0.72f));

        if ((_activeMods & GameplayMods.Easy) != 0)
        {
            string livesText = $"EZ VIDAS x{_session.RemainingExtraLives + 1}";
            _fonts.DrawText(livesText, new Vector2(hpX + hpBarW + 12f, sleekHpY - 1f), 13, theme.SecondaryAccent, bold: true);
        }

        // 2. Top-Right: Crisp Tabular Score, Accuracy & Circular Song Progress Ring
        float rightMargin = 24f;
        long scoreRounded = (long)Math.Round(_displayedScore);
        if (scoreRounded != _cachedScore)
        {
            _cachedScore = scoreRounded;
            _cachedScoreStr = ScreenUiHelper.FormatScore8(scoreRounded);
        }

        int accBasis = (int)Math.Round(_session.Accuracy * 100.0);
        if (accBasis != _cachedAccBasis)
        {
            _cachedAccBasis = accBasis;
            _cachedAccStr = $"{_session.Accuracy:F2}%";
        }

        if (!theme.IsLightMode)
            _fonts.DrawTextRight(_cachedScoreStr, new Vector2(screenW - rightMargin, 16f), 38, new Color(0, 0, 0, 145), bold: true);
        _fonts.DrawTextRight(_cachedScoreStr, new Vector2(screenW - rightMargin, 14f), 38, theme.TextPrimary, bold: true);

        float ringRadius = 15f;
        Vector2 ringCenter = new(screenW - rightMargin - ringRadius, 74f);
        float songProgress = (float)ComputeProgress01(tMs);

        Raylib.DrawCircleV(ringCenter, ringRadius + 1f, UiTheme.WithAlpha(theme.PanelFill, 0.55f));
        Raylib.DrawRing(ringCenter, ringRadius - 3.5f, ringRadius, 0f, 360f, 28, UiTheme.WithAlpha(theme.PanelBorder, 0.55f));
        if (songProgress > 0.005f)
        {
            Raylib.DrawRing(ringCenter, ringRadius - 3.8f, ringRadius + 0.4f, -90f, -90f + 360f * songProgress, 32, theme.PrimaryAccent);
        }

        if (!theme.IsLightMode)
            _fonts.DrawTextRight(_cachedAccStr, new Vector2(ringCenter.X - ringRadius - 12f, 61f), 22, new Color(0, 0, 0, 140), bold: true);
        _fonts.DrawTextRight(_cachedAccStr, new Vector2(ringCenter.X - ringRadius - 12f, 59f), 22, theme.PrimaryAccent, bold: true);

        int curSec = Math.Max(0, (int)Math.Floor((Math.Max(0.0, tMs) / _playbackRate) / 1000.0));
        int totSec = Math.Max(1, (int)Math.Ceiling((_mapEndMs / _playbackRate) / 1000.0));
        if (curSec != _cachedCurSec || totSec != _cachedTotalSec)
        {
            _cachedCurSec = curSec;
            _cachedTotalSec = totSec;
            _cachedTimeStr = $"{curSec / 60:D2}:{curSec % 60:D2} / {totSec / 60:D2}:{totSec % 60:D2}";
        }
        _fonts.DrawTextRight(_cachedTimeStr, new Vector2(screenW - rightMargin, 96f), 13, theme.TextMuted, bold: true);

        float badgeY = 118f;
        if (_isReplayPlayback)
        {
            const string replayText = "REPLAY";
            Vector2 repSize = _fonts.MeasureText(replayText, 12, bold: true);
            float repPillW = repSize.X + 20f;
            Rectangle repPill = new(screenW - rightMargin - repPillW, badgeY, repPillW, 24f);
            Color repCol = new(0xFF, 0xCC, 0x22, 255);
            Raylib.DrawRectangleRounded(repPill, 0.48f, 6, UiTheme.WithAlpha(repCol, theme.IsLightMode ? 0.18f : 0.30f));
            Raylib.DrawRectangleRoundedLinesEx(repPill, 0.48f, 6, 1.2f, UiTheme.WithAlpha(repCol, 0.90f));
            _fonts.DrawTextCentered(
                replayText,
                new Vector2(repPill.X + repPill.Width * 0.5f, repPill.Y + repPill.Height * 0.5f),
                12,
                theme.IsLightMode ? theme.TextPrimary : Color.White,
                bold: true);
            badgeY += 30f;
        }
        else if (_autoplayEnabled)
        {
            const string autoText = "AUTOPLAY";
            Vector2 autoSize = _fonts.MeasureText(autoText, 12, bold: true);
            float autoPillW = autoSize.X + 20f;
            Rectangle autoPill = new(screenW - rightMargin - autoPillW, badgeY, autoPillW, 24f);
            Color autoCol = new(0x66, 0xCC, 0xFF, 255);
            Raylib.DrawRectangleRounded(autoPill, 0.48f, 6, UiTheme.WithAlpha(autoCol, theme.IsLightMode ? 0.18f : 0.30f));
            Raylib.DrawRectangleRoundedLinesEx(autoPill, 0.48f, 6, 1.2f, UiTheme.WithAlpha(autoCol, 0.90f));
            _fonts.DrawTextCentered(
                autoText,
                new Vector2(autoPill.X + autoPill.Width * 0.5f, autoPill.Y + autoPill.Height * 0.5f),
                12,
                theme.IsLightMode ? theme.TextPrimary : Color.White,
                bold: true);
            badgeY += 30f;
        }

        if (!string.IsNullOrWhiteSpace(_activeModsBadge) && !_autoplayEnabled)
        {
            Vector2 modSize = _fonts.MeasureText(_activeModsBadge, 12, bold: true);
            float modPillW = modSize.X + 18f;
            Rectangle modPill = new(screenW - rightMargin - modPillW, badgeY, modPillW, 24f);
            Color modCol = theme.PrimaryAccent;
            Raylib.DrawRectangleRounded(modPill, 0.48f, 6, UiTheme.WithAlpha(modCol, theme.IsLightMode ? 0.16f : 0.28f));
            Raylib.DrawRectangleRoundedLinesEx(modPill, 0.48f, 6, 1.15f, UiTheme.WithAlpha(modCol, 0.88f));
            _fonts.DrawTextCentered(
                _activeModsBadge,
                new Vector2(modPill.X + modPill.Width * 0.5f, modPill.Y + modPill.Height * 0.5f),
                12,
                theme.IsLightMode ? theme.TextPrimary : Color.White,
                bold: true);
            badgeY += 30f;
        }

        if (Math.Abs(_playbackRate - 1.0) > 0.01)
        {
            string rateText = $"VEL {_playbackRate:F2}x";
            Vector2 rateSize = _fonts.MeasureText(rateText, 12, bold: true);
            float pillW = rateSize.X + 18f;
            Rectangle pill = new(screenW - rightMargin - pillW, badgeY, pillW, 24f);
            Color rateCol = _playbackRate > 1.0 ? theme.SecondaryAccent : theme.PrimaryAccent;
            Raylib.DrawRectangleRounded(pill, 0.48f, 6, UiTheme.WithAlpha(rateCol, theme.IsLightMode ? 0.16f : 0.28f));
            Raylib.DrawRectangleRoundedLinesEx(pill, 0.48f, 6, 1.15f, UiTheme.WithAlpha(rateCol, 0.85f));
            _fonts.DrawTextCentered(
                rateText,
                new Vector2(pill.X + pill.Width * 0.5f, pill.Y + pill.Height * 0.5f),
                12,
                theme.IsLightMode ? theme.TextPrimary : Color.White,
                bold: true);
        }

        // 3. Bottom-Left: Punchy Combo Counter + Combo Burst Toast
        if (_session.Combo != _cachedCombo)
        {
            _cachedCombo = _session.Combo;
            _cachedComboStr = $"{_cachedCombo}x";
        }

        float popScale = 1f + (_comboPopTimer > 0f ? 0.22f * (_comboPopTimer / 0.22f) : 0f);
        int comboFontSize = Math.Clamp((int)MathF.Round(48f * popScale), 42, 64);
        if (!theme.IsLightMode)
            _fonts.DrawText(_cachedComboStr, new Vector2(26f, screenH - 70f), comboFontSize, new Color(0, 0, 0, 155), bold: true);
        _fonts.DrawText(_cachedComboStr, new Vector2(26f, screenH - 72f), comboFontSize, theme.TextPrimary, bold: true);

        if (_comboBurstTimer > 0f)
        {
            float burstAlpha = Math.Clamp(_comboBurstTimer / 0.45f, 0f, 1f);
            float slideX = 22f + (1f - Math.Min(1f, (1.6f - _comboBurstTimer) * 5f)) * -24f;
            Raylib.DrawCircleGradient(
                new Vector2(0f, screenH * 0.5f),
                screenH * 0.42f,
                UiTheme.WithAlpha(theme.PrimaryAccent, 0.16f * burstAlpha),
                UiTheme.WithAlpha(theme.PrimaryAccent, 0f));

            Rectangle toastRect = new(slideX, screenH - 108f, 168f, 32f);
            ScreenUiHelper.DrawGlassPanel(toastRect, 0.45f, theme, burstAlpha, theme.PrimaryAccent);
            _fonts.DrawTextCentered(
                _comboBurstText,
                new Vector2(toastRect.X + toastRect.Width * 0.5f, toastRect.Y + toastRect.Height * 0.5f),
                15,
                UiTheme.WithAlpha(theme.PrimaryAccent, burstAlpha),
                bold: true);
        }

        // 4. Right Edge: 4-Key Overlay (Key1, Key2, M1, M2)
        RenderKeyOverlay(theme, screenW, screenH);

        // 5. Bottom-Center: Hit Error Bar
        RenderHitErrorBar(theme, screenW, screenH);
    }

    private void RenderKeyOverlay(UiTheme theme, int screenW, int screenH)
    {
        if (_settings.Key1 != _lastKey1Code)
        {
            _lastKey1Code = _settings.Key1;
            _cachedKey1Label = InputManager.GetKeyDisplayName(_lastKey1Code);
        }

        if (_settings.Key2 != _lastKey2Code)
        {
            _lastKey2Code = _settings.Key2;
            _cachedKey2Label = InputManager.GetKeyDisplayName(_lastKey2Code);
        }

        float tileW = 54f;
        float tileH = 38f;
        float gap = 6f;
        float totalH = tileH * 4f + gap * 3f;
        float x = screenW - tileW - 14f;
        float startY = (screenH - totalH) * 0.5f + 24f;

        for (int i = 0; i < 4; i++)
        {
            InputChannelId ch = (InputChannelId)i;
            InputChannelSnapshot snap = _input.GetChannel(ch);

            if (snap.TotalPresses != _cachedKeyCounts[i])
            {
                _cachedKeyCounts[i] = snap.TotalPresses;
                _cachedKeyCountStrs[i] = snap.TotalPresses.ToString();
            }

            string label = i switch
            {
                0 => _cachedKey1Label,
                1 => _cachedKey2Label,
                2 => "M1",
                _ => "M2"
            };

            bool mouseLocked = i >= 2 && _settings.DisableMouseButtonsInGameplay;
            float tileAlpha = mouseLocked ? 0.35f : 1f;
            Rectangle rect = new(x, startY + i * (tileH + gap), tileW, tileH);

            Color fill = snap.IsDown
                ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, theme.IsLightMode ? 0.25f : 0.45f)
                : theme.PanelFill;
            Color border = snap.IsDown ? theme.PrimaryAccent : theme.PanelBorder;

            Raylib.DrawRectangleRounded(rect, 0.24f, 8, UiTheme.WithAlpha(fill, tileAlpha));
            Raylib.DrawRectangleRoundedLinesEx(rect, 0.24f, 8, snap.IsDown ? 1.8f : 1.1f, UiTheme.WithAlpha(border, tileAlpha));

            _fonts.DrawTextCentered(label, new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 12f), 13, UiTheme.WithAlpha(theme.TextPrimary, tileAlpha), bold: true);
            _fonts.DrawTextCentered(_cachedKeyCountStrs[i], new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 28f), 11, UiTheme.WithAlpha(theme.TextMuted, tileAlpha));
        }
    }

    private void RenderHitErrorBar(UiTheme theme, int screenW, int screenH)
    {
        float barW = Math.Clamp(screenW * 0.22f, 220f, 320f);
        float barH = 7f;
        float barX = (screenW - barW) * 0.5f;
        float barY = screenH - 26f;
        float centerX = barX + barW * 0.5f;

        // Subtle glass capsule backdrop behind hit-error bar
        Raylib.DrawRectangleRounded(
            new Rectangle(barX - 10f, barY - 12f, barW + 20f, barH + 20f),
            0.5f,
            8,
            UiTheme.WithAlpha(theme.PanelFill, theme.IsLightMode ? 0.55f : 0.45f));

        double safeW50 = Math.Max(1.0, _w50);
        float w100Px = barW * (float)Math.Clamp(_w100 / safeW50, 0.0, 1.0);
        float w300Px = barW * (float)Math.Clamp(_w300 / safeW50, 0.0, 1.0);

        Color col50 = theme.IsLightMode ? new Color(217, 119, 6, 95) : new Color(234, 179, 8, 120);
        Color col100 = theme.IsLightMode ? new Color(16, 185, 129, 115) : new Color(52, 211, 153, 140);
        Color col300 = theme.IsLightMode ? UiTheme.WithAlpha(theme.PrimaryAccent, 0.55f) : UiTheme.WithAlpha(theme.PrimaryAccent, 0.72f);

        Raylib.DrawRectangleRounded(new Rectangle(barX, barY, barW, barH), 0.5f, 6, col50);
        Raylib.DrawRectangle((int)(centerX - w100Px * 0.5f), (int)barY, (int)w100Px, (int)barH, col100);
        Raylib.DrawRectangle((int)(centerX - w300Px * 0.5f), (int)barY, (int)w300Px, (int)barH, col300);

        // Center 0ms tick
        Raylib.DrawLineEx(new Vector2(centerX, barY - 4f), new Vector2(centerX, barY + barH + 4f), 2f, theme.TextPrimary);

        // Recent hit error ticks
        for (int i = 0; i < ErrorTickPoolSize; i++)
        {
            ref readonly ErrorTick tick = ref _errorTicks[i];
            if (!tick.Active)
                continue;

            float life01 = 1f - Math.Clamp(tick.AgeSec / ErrorTickLifetimeSec, 0f, 1f);
            float norm = (float)Math.Clamp(tick.ErrorMs / safeW50, -1.0, 1.0);
            float tx = centerX + norm * (barW * 0.5f);
            Raylib.DrawLineEx(
                new Vector2(tx, barY - 4f),
                new Vector2(tx, barY + barH + 4f),
                2f,
                UiTheme.WithAlpha(theme.TextPrimary, life01 * 0.85f));
        }

        // Moving average caret (visual CCW winding in screen space)
        float avgNorm = (float)Math.Clamp(_smoothedErrorMeanMs / safeW50, -1.0, 1.0);
        float avgX = centerX + avgNorm * (barW * 0.5f);
        Raylib.DrawTriangle(
            new Vector2(avgX - 4.5f, barY - 9f),
            new Vector2(avgX, barY - 2f),
            new Vector2(avgX + 4.5f, barY - 9f),
            theme.SecondaryAccent);
    }

    private bool CanSkipIntro(double tMs, out double skipTargetMs)
    {
        skipTargetMs = 0.0;
        if (_introSkipped || _isPaused || _isFailed || _sortedObjects.Length == 0)
            return false;

        if (_firstObjectTimeMs <= 5000.0)
            return false;

        skipTargetMs = _firstObjectTimeMs - Math.Max(2200.0, _preemptMs + 1000.0);
        return skipTargetMs > 1000.0 && tMs >= -500.0 && tMs < skipTargetMs - 400.0;
    }

    private void SkipIntroTo(double targetMs)
    {
        _introSkipped = true;
        double offset = (double.IsFinite(_settings.GlobalAudioOffsetMs) ? _settings.GlobalAudioOffsetMs : 0.0)
            + (double.IsFinite(_context.Metadata.LocalAudioOffsetMs) ? Math.Clamp(_context.Metadata.LocalAudioOffsetMs, -150.0, 150.0) : 0.0);
        double audioTargetMs = Math.Max(0.0, targetMs - offset);
        _audio.Mixer.SeekMs(audioTargetMs);
        _audio.Mixer.Play();
        _audio.Clock.SeekTo(targetMs, musicAlreadyStarted: true);
        _audio.Clock.Resume();
        _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
    }

    private void RenderSkipIntroButton(int screenW, int screenH, UiTheme theme, double skipTargetMs)
    {
        float btnW = 248f;
        float btnH = 52f;
        float pulse = 0.5f + 0.5f * MathF.Sin((float)_bgTimeSec * 6.5f);
        Rectangle rect = new(screenW - btnW - 28f, screenH - btnH - 42f, btnW, btnH);

        Vector2 cursorScreen = _activeCursorScreenPos;
        bool hovered = UiPrimitives.CheckPointInParallelogram(cursorScreen, rect, 14f);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        UiPrimitives.DrawParallelogram(
            new Rectangle(rect.X - 3f, rect.Y - 2f, rect.Width + 6f, rect.Height + 4f),
            14f,
            UiTheme.WithAlpha(theme.PrimaryAccent, 0.18f + 0.16f * pulse));

        UiPrimitives.DrawParallelogram(
            rect,
            14f,
            UiTheme.WithAlpha(hovered ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, 0.35f) : theme.PanelFill, 0.92f));
        UiPrimitives.DrawParallelogramLines(
            rect,
            14f,
            hovered ? 2.2f : 1.5f,
            hovered ? Color.White : theme.PrimaryAccent);

        _fonts.DrawTextCentered(
            "PULAR INTRO  >>",
            new Vector2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.38f),
            17,
            Color.White,
            bold: true);
        _fonts.DrawTextCentered(
            "Pressione Espaço ou clique",
            new Vector2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.74f),
            11,
            theme.SecondaryAccent,
            bold: true);

        if (clicked)
            SkipIntroTo(skipTargetMs);
    }

    private void RenderResumeCountdown(double tMs, UiTheme theme, int screenW, int screenH)
    {
        double remMs = Math.Max(0.0, _resumeBannerUntilMs - tMs);
        float frac = (float)Math.Clamp(remMs / Math.Max(1.0, _resumeTotalRewindMs), 0.0, 1.0);
        int digit = Math.Clamp((int)Math.Ceiling(frac * 3f), 1, 3);
        string text = digit == 1 ? "1" : digit == 2 ? "2" : "3";

        Vector2 center = new(screenW * 0.5f, 84f);
        float r = 28f;
        Raylib.DrawCircleV(center, r + 4f, UiTheme.WithAlpha(theme.PanelFill, 0.85f));
        Raylib.DrawRing(center, r - 3.5f, r, -90f, -90f + 360f * frac, 36, theme.PrimaryAccent);
        _fonts.DrawTextCentered(text, center, 24, theme.TextPrimary, bold: true);
    }

    private float ComputeObjectAlpha(double startTimeMs, ObjectRuntimeState state, double tMs)
    {
        if (state.IsCompleted)
            return 1f - (float)Math.Clamp((tMs - state.CompletedTimeMs) / HitFadeOutMs, 0.0, 1.0);

        float fadeIn = (float)Math.Clamp((tMs - (startTimeMs - _preemptMs)) / Math.Max(1.0, _fadeInMs), 0.0, 1.0);
        if (!_isHidden)
            return fadeIn;

        double hdFadeStart = startTimeMs - 0.60 * _preemptMs;
        double hdFadeEnd = startTimeMs - 0.30 * _preemptMs;
        if (tMs <= hdFadeStart)
            return fadeIn;

        float hdFadeOut = 1f - (float)Math.Clamp((tMs - hdFadeStart) / Math.Max(1.0, hdFadeEnd - hdFadeStart), 0.0, 1.0);
        return MathF.Min(fadeIn, hdFadeOut);
    }

    private void ApplyEffectiveAudioSettings()
    {
        _audio.ApplySettings(_settings, _context.Metadata.LocalAudioOffsetMs);
        if (_isReplayPlayback)
        {
            _audio.Mixer.PlaybackRate = _playbackRate;
            _audio.Clock.PlaybackRate = _playbackRate;
        }
    }

    private GameplayInputState ComputeRelaxInput(double currentTimeMs, Vector2 cursorOsu)
    {
        int presses = 0;
        bool hold = false;
        float hitRadiusSq = _circleRadius * _circleRadius * 1.12f;
        double triggerWindow = Math.Max(16.0, _w300 * 0.80);

        for (int i = 0; i < _sortedObjects.Length; i++)
        {
            ObjectRuntimeState st = _session.ObjectStates[i];
            if (st.IsCompleted)
                continue;

            HitObject obj = _sortedObjects[i];
            if (obj is Spinner sp)
            {
                if (currentTimeMs >= sp.StartTimeMs && currentTimeMs <= sp.EndTimeMs)
                    hold = true;
                continue;
            }

            if (obj is Slider sl && (st.IsHeadHit || currentTimeMs >= sl.StartTimeMs) && currentTimeMs <= sl.EndTimeMs)
            {
                hold = true;
            }

            if (i != _lastRelaxAutoHitIndex &&
                (!st.IsHeadHit || obj is HitCircle) &&
                Math.Abs(currentTimeMs - obj.StartTimeMs) <= triggerWindow)
            {
                if (Vector2.DistanceSquared(cursorOsu, obj.Position) <= hitRadiusSq)
                {
                    presses = 1;
                    hold = true;
                    _lastRelaxAutoHitIndex = i;
                    break;
                }
            }
        }

        return new GameplayInputState(cursorOsu, presses, hold);
    }

    private void RenderFollowPoints(double tMs, UiTheme theme)
    {
        if (_sortedObjects.Length < 2)
            return;

        Color dotColor = theme.IsLightMode ? theme.TextMuted : Color.White;
        for (int i = 1; i < _sortedObjects.Length; i++)
        {
            HitObject next = _sortedObjects[i];
            if (next.NewCombo || next is Spinner)
                continue;

            HitObject prev = _sortedObjects[i - 1];
            if (prev is Spinner)
                continue;

            double prevEnd = prev is Slider ? prev.EndTimeMs : prev.StartTimeMs;
            double gapMs = next.StartTimeMs - prevEnd;
            if (gapMs <= 20.0 || gapMs > 2400.0)
                continue;

            if (tMs < next.StartTimeMs - _preemptMs || tMs > next.StartTimeMs)
                continue;

            Vector2 startOsu = prev is Slider && _session.ObjectStates[i - 1].Curve is SliderCurve prevCurve
                ? prevCurve.PositionAtProgress((prev is Slider sl && (sl.Repeats & 1) == 0) ? 0.0 : 1.0)
                : prev.Position;
            Vector2 endOsu = next.Position;
            Vector2 deltaOsu = endOsu - startOsu;
            float distOsu = deltaOsu.Length();
            if (distOsu < _circleRadius * 2.1f)
                continue;

            Vector2 startScreen = _playfield.PlayfieldToScreen(startOsu);
            Vector2 endScreen = _playfield.PlayfieldToScreen(endOsu);
            float spacingOsu = 32f;
            int dotCount = Math.Clamp((int)MathF.Floor((distOsu - _circleRadius * 1.6f) / spacingOsu), 1, 14);
            float dotRadius = MathF.Max(2.2f, _playfield.ScaleLength(3.0f));

            for (int d = 1; d <= dotCount; d++)
            {
                float frac = (float)d / (dotCount + 1);
                double dotFadeInTime = prevEnd + frac * gapMs - _preemptMs * 0.72;
                double dotFadeOutTime = prevEnd + frac * gapMs;
                float alphaIn = (float)Math.Clamp((tMs - dotFadeInTime) / 140.0, 0.0, 1.0);
                float alphaOut = 1f - (float)Math.Clamp((tMs - (dotFadeOutTime - 110.0)) / 130.0, 0.0, 1.0);
                float a = MathF.Min(alphaIn, alphaOut) * 0.42f;
                if (a <= 0.01f)
                    continue;

                Vector2 p = Vector2.Lerp(startScreen, endScreen, frac);
                Raylib.DrawCircleV(p, dotRadius, UiTheme.WithAlpha(dotColor, a));
            }
        }
    }

    private void RenderFlashlightOverlay(Vector2 cursorScreen, int screenW, int screenH)
    {
        float radiusFactor = _session.Combo >= 200 ? 0.72f : (_session.Combo >= 100 ? 0.85f : 1.0f);
        float innerRadius = _playfield.ScaleLength(132f) * radiusFactor;
        float outerRadius = innerRadius * 1.55f;

        Color clearCenter = new((byte)0, (byte)0, (byte)0, (byte)0);
        Color darkEdge = new((byte)4, (byte)4, (byte)8, (byte)252);
        Raylib.DrawCircleGradient(cursorScreen, outerRadius, clearCenter, darkEdge);

        int left = Math.Clamp((int)MathF.Floor(cursorScreen.X - outerRadius), 0, screenW);
        int right = Math.Clamp((int)MathF.Ceiling(cursorScreen.X + outerRadius), 0, screenW);
        int top = Math.Clamp((int)MathF.Floor(cursorScreen.Y - outerRadius), 0, screenH);
        int bottom = Math.Clamp((int)MathF.Ceiling(cursorScreen.Y + outerRadius), 0, screenH);

        if (top > 0)
            Raylib.DrawRectangle(0, 0, screenW, top, darkEdge);
        if (bottom < screenH)
            Raylib.DrawRectangle(0, bottom, screenW, screenH - bottom, darkEdge);
        if (left > 0)
            Raylib.DrawRectangle(0, top, left, Math.Max(0, bottom - top), darkEdge);
        if (right < screenW)
            Raylib.DrawRectangle(right, top, screenW - right, Math.Max(0, bottom - top), darkEdge);

        // Fill corner triangles outside circle within bounding box
        Raylib.DrawRing(cursorScreen, outerRadius - 2f, outerRadius * 1.48f, 0f, 360f, 48, darkEdge);
    }

    private static float ComputeShakeOffsetOsu(ObjectRuntimeState state, double tMs)
    {
        if (tMs < state.LastShakeTimeMs || tMs - state.LastShakeTimeMs >= ShakeDurationMs)
            return 0f;

        float shakeT = (float)((tMs - state.LastShakeTimeMs) / ShakeDurationMs);
        return MathF.Sin(shakeT * MathF.PI * 5f) * (1f - shakeT) * 7f;
    }

    private double ComputeProgress01(double tMs) =>
        Math.Clamp(tMs / Math.Max(1.0, _mapEndMs), 0.0, 1.0);

    private bool IsPauseKeyPressed()
    {
        if (_settings.PauseKey > 0 && Raylib.IsKeyPressed((KeyboardKey)_settings.PauseKey))
            return true;
        return _settings.PauseKey != (int)KeyboardKey.Escape && Raylib.IsKeyPressed(KeyboardKey.Escape);
    }

    private void SpawnParticleBurst(Vector2 osuPos, Color color, int count)
    {
        Vector2 originScreen = _playfield.PlayfieldToScreen(osuPos);
        for (int i = 0; i < count; i++)
        {
            float angle = (MathF.Tau * i / count) + (_particleCursor * 0.37f);
            float speed = _playfield.ScaleLength(65f + (i % 3) * 35f);
            _particles[_particleCursor] = new Particle
            {
                ScreenPos = originScreen,
                Velocity = new Vector2(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed),
                Color = color,
                LifeSec = 0f,
                MaxLifeSec = 0.28f + (i % 3) * 0.06f,
                Size = 3.2f + (i % 2) * 1.4f,
                Active = true
            };
            _particleCursor = (_particleCursor + 1) % ParticlePoolSize;
        }
    }

    private void SpawnJudgmentPopup(Vector2 osuPos, string label, Color color) =>
        SpawnJudgmentPopup(osuPos, label, string.Empty, color);

    private void SpawnJudgmentPopup(Vector2 osuPos, string label, string subLabel, Color color)
    {
        _popups[_popupCursor] = new JudgmentPopup
        {
            ScreenPos = _playfield.PlayfieldToScreen(osuPos),
            Label = label,
            SubLabel = subLabel,
            Color = color,
            AgeSec = 0f,
            DurationSec = 0.48f,
            Active = true
        };
        _popupCursor = (_popupCursor + 1) % PopupPoolSize;
    }

    private void PushErrorTick(double errorMs)
    {
        if (!double.IsFinite(errorMs))
            return;

        _errorTicks[_errorTickCursor] = new ErrorTick
        {
            ErrorMs = errorMs,
            AgeSec = 0f,
            Active = true
        };
        _errorTickCursor = (_errorTickCursor + 1) % ErrorTickPoolSize;
        _smoothedErrorMeanMs = _smoothedErrorMeanMs * 0.80f + (float)errorMs * 0.20f;
    }

    private void SyncApproachRate()
    {
        float overrideAr = _settings.ApproachRateOverride;
        if (MathF.Abs(overrideAr - _appliedArOverride) < 0.001f && _preemptMs > 1.0)
            return;

        _appliedArOverride = overrideAr;
        float effectiveAr = _settings.ResolveEffectiveAr(_playableBeatmap.Ar);
        double basePreempt = DifficultyMetrics.PreemptMs(effectiveAr);
        double baseFadeIn = DifficultyMetrics.FadeInMs(effectiveAr);

        if (_playbackRate > 1.50)
        {
            // Keep approach circles readable even at extreme 2x–4x speeds (~260ms real-time floor)
            _preemptMs = Math.Max(basePreempt, 260.0 * _playbackRate);
            _fadeInMs = _preemptMs * (baseFadeIn / Math.Max(1.0, basePreempt));
        }
        else
        {
            _preemptMs = basePreempt;
            _fadeInMs = baseFadeIn;
        }
    }

    private static HitObject[] SortObjectsStable(IReadOnlyList<HitObject> objects)
    {
        if (objects.Count == 0)
            return Array.Empty<HitObject>();

        var indexed = new (HitObject Obj, int Index)[objects.Count];
        for (int i = 0; i < objects.Count; i++)
            indexed[i] = (objects[i], i);

        Array.Sort(indexed, static (a, b) =>
        {
            int cmp = a.Obj.StartTimeMs.CompareTo(b.Obj.StartTimeMs);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var sorted = new HitObject[objects.Count];
        for (int i = 0; i < indexed.Length; i++)
            sorted[i] = indexed[i].Obj;
        return sorted;
    }

    private static string[] BuildComboNumberCache(int maxCached)
    {
        var arr = new string[maxCached + 1];
        for (int i = 0; i <= maxCached; i++)
            arr[i] = i.ToString();
        return arr;
    }

    private static string GetComboNumberString(int number) =>
        (uint)number < (uint)PreCachedComboNumbers.Length ? PreCachedComboNumbers[number] : number.ToString();

    private struct Particle
    {
        public Vector2 ScreenPos;
        public Vector2 Velocity;
        public Color Color;
        public float LifeSec;
        public float MaxLifeSec;
        public float Size;
        public bool Active;
    }

    private struct JudgmentPopup
    {
        public Vector2 ScreenPos;
        public string Label;
        public string SubLabel;
        public Color Color;
        public float AgeSec;
        public float DurationSec;
        public bool Active;
    }

    private struct ErrorTick
    {
        public double ErrorMs;
        public float AgeSec;
        public bool Active;
    }
}
