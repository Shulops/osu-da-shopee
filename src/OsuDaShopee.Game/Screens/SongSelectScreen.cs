using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Generator;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Skins;
using OsuDaShopee.Core.Storage;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Modern, theme-adaptive Song Select screen featuring drag-and-drop & file dialog MP3 import,
/// background DSP analysis modal, interactive waveform chorus preview, 3 difficulty cards,
/// beatmap regeneration, and smooth transition into borderless <see cref="GameplayScreen"/>.
/// </summary>
public sealed class SongSelectScreen : IGameScreen, IDisposable
{
    private const int MaxCachedAudioEntries = 6;
    private const int MaxCachedThumbnails = 32;
    private const int BlurTargetWidth = 1280;
    private const int BlurTargetHeight = 720;
    private const float ToastDurationSec = 3.8f;

    private readonly LibraryStore _store;
    private readonly AudioEngine _audio;
    private readonly UserSettings _settings;
    private readonly ThemeManager _themes;
    private readonly ShaderLibrary _shaders;
    private readonly FontManager _fonts;
    private readonly SliderRenderer _sliders;
    private readonly CursorTrailRenderer _cursorTrail;
    private readonly InputManager _input;
    private readonly ScreenManager _screens;
    private readonly Action _openSettings;
    private readonly OsuSkinManager? _skins;
    private readonly ImportBrowserOverlay? _importBrowser;
    private readonly UrlImportTrimOverlay _urlImportOverlay;
    private readonly Action? _onBackToMenu;

    private readonly ParallaxController _parallax = new();
    private float _emblemHover01;
    private float _playHover01;
    private float _animAr = 7.5f;
    private float _animCs = 4.0f;
    private float _animOd = 6.5f;
    private float _animHp = 5.0f;
    private float _lastMusicEnergy;

    private readonly BeatmapGeneratorPipeline _pipeline = new();
    private readonly StarRatingCalculator _srCalculator = new();
    private string _cachedScaledSrMapId = string.Empty;
    private float _cachedScaledSrRate = -1f;
    private double _cachedScaledSrValue;
    private readonly DemoTrackBundle _demoBundle;
    private readonly LibrarySongEntry _demoEntry;
    private readonly List<LibrarySongEntry> _allSongs = new();
    private readonly List<LibrarySongEntry> _filteredSongs = new();

    private readonly Dictionary<string, CachedSongAudio> _audioCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _audioCacheOrder = new();
    private readonly Dictionary<string, Texture2D> _thumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _thumbnailCacheOrder = new();
    private readonly HashSet<string> _failedCoverSongIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly float[] _spectrumBars = new float[32];

    private readonly object _jobLock = new();
    private BackgroundJobState? _activeJob;

    private readonly object _previewLock = new();
    private CancellationTokenSource? _previewCts;
    private PreviewDecodeResult? _pendingPreviewResult;
    private string? _decodingSongId;

    private RenderTexture2D _blurTargetA;
    private RenderTexture2D _blurTargetB;
    private bool _blurTargetsCreated;
    private bool _hasBlurredBg;
    private bool _blurDirty;
    private string? _blurredSongId;

    private string _selectedSongId = string.Empty;
    private DifficultyPreset _selectedDifficulty = DifficultyPreset.Normal;
    private BeatmapFocusMode _selectedFocusMode = BeatmapFocusMode.Auto;
    private LibrarySortMode _sortMode = LibrarySortMode.Recent;
    private int _selectedBeatmapIndex;
    private float _osuDiffScrollOffset;
    private float _lastDiffCardStride = 360f;
    private float _lastDiffViewportWidth = 1080f;
    private bool _pendingLaunchOnDecode;
    private bool _pendingOpenFileDialog;
    private bool _previewStartedForCurrent;
    private bool _previewPaused;
    private bool _userRequestedPreview;

    private string _searchQuery = string.Empty;
    private bool _searchFocused;
    private float _scrollOffset;
    private float _targetScrollOffset;
    private float _rightScrollOffset;
    private float _rightTargetScrollOffset;
    private float _lastRightContentHeight;
    private double _animTimeSec;

    private string _toastMessage = string.Empty;
    private bool _toastIsError;
    private float _toastTimerSec;
    private bool _disposed;

    public SongSelectScreen(
        LibraryStore store,
        AudioEngine audio,
        UserSettings settings,
        ThemeManager themes,
        ShaderLibrary shaders,
        FontManager fonts,
        SliderRenderer sliders,
        CursorTrailRenderer cursorTrail,
        InputManager input,
        ScreenManager screens,
        Action openSettings,
        OsuSkinManager? skins = null,
        ImportBrowserOverlay? importBrowser = null,
        Action? onBackToMenu = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(shaders);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(sliders);
        ArgumentNullException.ThrowIfNull(cursorTrail);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(screens);
        ArgumentNullException.ThrowIfNull(openSettings);

        _store = store;
        _audio = audio;
        _settings = settings;
        _themes = themes;
        _shaders = shaders;
        _fonts = fonts;
        _sliders = sliders;
        _cursorTrail = cursorTrail;
        _input = input;
        _screens = screens;
        _openSettings = openSettings;
        _skins = skins;
        _importBrowser = importBrowser;
        _urlImportOverlay = new UrlImportTrimOverlay(themes, fonts, audio, Path.Combine(store.RootDirectory, "DownloadsTemp"));
        _onBackToMenu = onBackToMenu;

        _demoBundle = DemoBeatmapFactory.Create(_audio.SampleRate);
        _demoEntry = new LibrarySongEntry
        {
            Metadata = _demoBundle.Metadata,
            FolderPath = string.Empty,
            AudioFilePath = string.Empty,
            CoverFilePath = null,
            Beatmaps = _demoBundle.Beatmaps,
            BestScores = _store.LoadDemoScores(),
            IsBuiltInDemo = true
        };

        ReloadLibrary(selectDefaultIfNeeded: true);
    }

    public int SongCount => _allSongs.Count;

    public void RequestImportBrowserOnNextFrame()
    {
        _pendingOpenFileDialog = true;
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _parallax.Reset();
        _emblemHover01 = 0f;
        _playHover01 = 0f;
        _pendingLaunchOnDecode = false;
        _searchFocused = false;
        ReloadLibrary(selectDefaultIfNeeded: false);

        if (GetSelectedSong() is { } current)
        {
            EnsureBlurredBackground(current);
            if (_userRequestedPreview && !_previewPaused)
                StartPreviewForSong(current);
            else
                _previewStartedForCurrent = false;
        }
    }

    public void OnExit()
    {
        CancelPendingPreviewDecode();
        _audio.StopPreview();
        _pendingLaunchOnDecode = false;
        _pendingOpenFileDialog = false;
        _searchFocused = false;
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _animTimeSec += safeDt;

        if (_toastTimerSec > 0f)
            _toastTimerSec = MathF.Max(0f, _toastTimerSec - (float)safeDt);

        _audio.ApplySettings(_settings);
        _audio.UpdateClock(safeDt * 1000.0);

        int sw = Math.Max(1, Raylib.GetScreenWidth());
        int sh = Math.Max(1, Raylib.GetScreenHeight());
        _parallax.Update(Raylib.GetMousePosition(), sw, sh, safeDt);

        PollBackgroundJob();
        PollPreviewDecode();
        MaintainPreviewLoop();
        HandleDragAndDrop();

        float smooth = 1f - MathF.Exp((float)(-safeDt * 16.0));
        _scrollOffset += (_targetScrollOffset - _scrollOffset) * smooth;
        _rightScrollOffset += (_rightTargetScrollOffset - _rightScrollOffset) * smooth;

        // Smoothly animate beatmap attribute bars (osu!lazer feel) including live AR override!
        if (GetSelectedSong() is { } selSong && ResolveBeatmapForSelectedDifficulty(selSong) is { } selMap)
        {
            float statLerp = 1f - MathF.Exp((float)(-safeDt * 12.0));
            float effectiveAr = _settings.ResolveEffectiveAr(selMap.Ar);
            _animAr += (effectiveAr - _animAr) * statLerp;
            _animCs += (selMap.Cs - _animCs) * statLerp;
            _animOd += (selMap.Od - _animOd) * statLerp;
            _animHp += (selMap.Hp - _animHp) * statLerp;
        }

        if (!IsBackgroundJobRunning())
        {
            if (_pendingOpenFileDialog)
            {
                _pendingOpenFileDialog = false;
                OpenImportFileDialog();
            }
            else
            {
                HandleKeyboardShortcuts();
            }
        }

        if (_blurDirty && GetSelectedSong() is { } blurSong)
        {
            _blurDirty = false;
            EnsureBlurredBackground(blurSong);
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        if (_blurDirty && GetSelectedSong() is { } blurSong)
        {
            _blurDirty = false;
            EnsureBlurredBackground(blurSong);
        }

        _audio.Mixer.CopySpectrumBars(_spectrumBars);
        float energy = ComputeEnergy(_spectrumBars);
        _lastMusicEnergy = _lastMusicEnergy * 0.80f + energy * 0.20f;
        float bgDim = Math.Clamp(Math.Max(0.42f, _settings.BackgroundDim * 0.72f), 0f, 1f);

        Texture2D? bgTex = _hasBlurredBg && _blurTargetsCreated ? _blurTargetB.Texture : null;
        if (_screens.HasOverlay)
            _parallax.Update(Raylib.GetMousePosition(), screenW, screenH, Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f));
        float parallaxIntensity = _settings.ParallaxIntensity;
        float bgOverscan = ParallaxController.ComputeOverscanScale(ParallaxController.DefaultBackgroundShiftPx, parallaxIntensity, screenW, screenH);
        Vector2 bgParallax = _parallax.GetLayerOffset(ParallaxController.DefaultBackgroundShiftPx, parallaxIntensity, invert: true);
        Vector2 menuParallax = _parallax.GetLayerOffset(6.5f, parallaxIntensity, invert: false);

        ScreenUiHelper.DrawFullScreenBackdrop(bgTex, _shaders, theme, (float)_animTimeSec, energy, bgDim, screenW, screenH, bgParallax, bgOverscan);
        RenderBackdropSpectrumBars(screenW, screenH, theme);

        bool modalBlocking = IsBackgroundJobRunning();
        bool overlayBlocking = _screens.HasOverlay || _screens.IsTransitioning;

        ComputeLayout(screenW, screenH, menuParallax, out MenuLayout layout);

        RenderTopBar(layout, theme, modalBlocking || overlayBlocking);
        RenderLeftLibrary(layout, theme, modalBlocking || overlayBlocking);
        RenderRightDetails(layout, theme, modalBlocking || overlayBlocking);

        if (IsBackgroundJobRunning())
            RenderAnalyzingModal(screenW, screenH, theme);

        if (_toastTimerSec > 0f)
        {
            float toastAlpha = Math.Clamp(_toastTimerSec / 0.35f, 0f, 1f);
            UiPrimitives.DrawToast(_toastMessage, _toastIsError, toastAlpha, screenW, screenH, _fonts, theme);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        CancelPendingPreviewDecode();

        foreach (Texture2D tex in _thumbnailCache.Values)
        {
            if (tex.Id != 0 && Raylib.IsTextureValid(tex))
                Raylib.UnloadTexture(tex);
        }
        _thumbnailCache.Clear();
        _thumbnailCacheOrder.Clear();

        if (_blurTargetsCreated)
        {
            if (Raylib.IsRenderTextureValid(_blurTargetA))
                Raylib.UnloadRenderTexture(_blurTargetA);
            if (Raylib.IsRenderTextureValid(_blurTargetB))
                Raylib.UnloadRenderTexture(_blurTargetB);
            _blurTargetsCreated = false;
            _hasBlurredBg = false;
        }
    }

    internal bool LaunchSelectedGameplay(ReplayData? replayToPlay = null)
    {
        LibrarySongEntry? entry = GetSelectedSong();
        if (entry is null)
            return false;

        Beatmap? beatmap = ResolveBeatmapForSelectedDifficulty(entry);
        if (beatmap is null)
        {
            ShowToast("Nenhum mapa disponível para esta faixa.", isError: true);
            return false;
        }

        if (!TryGetSongAudio(entry, out float[] stereoPcm, out int sampleRate))
        {
            _pendingLaunchOnDecode = true;
            BeginAsyncPreviewDecode(entry);
            ShowToast("Carregando áudio da faixa...", isError: false);
            return false;
        }

        _pendingLaunchOnDecode = false;
        CancelPendingPreviewDecode();
        _audio.StopPreview();

        EnsureBlurredBackground(entry);
        Texture2D? bgTex = _hasBlurredBg && _blurTargetsCreated ? _blurTargetB.Texture : null;

        GameplayContext BuildContext(ReplayData? replay) => new()
        {
            Metadata = entry.Metadata,
            Beatmap = beatmap,
            StereoPcm = stereoPcm,
            SampleRate = sampleRate,
            BlurredBackgroundTexture = bgTex,
            ReplayToPlay = replay,
            OnCompleted = record =>
            {
                _store.SaveBestScoreById(entry, beatmap, record);
            },
            OnReplayRecorded = recorded =>
            {
                try { _store.SaveReplay(entry, recorded); } catch { }
            },
            OnWatchReplay = watchReplay =>
            {
                var repGameplay = new GameplayScreen(
                    BuildContext(watchReplay),
                    _audio,
                    _settings,
                    _themes,
                    _shaders,
                    _fonts,
                    _sliders,
                    _cursorTrail,
                    _input,
                    _screens,
                    _skins);
                _screens.TransitionTo(repGameplay);
            },
            OnExitToMenu = () => _screens.TransitionTo(this),
            OnOpenSettings = _openSettings
        };

        var gameplay = new GameplayScreen(
            BuildContext(replayToPlay),
            _audio,
            _settings,
            _themes,
            _shaders,
            _fonts,
            _sliders,
            _cursorTrail,
            _input,
            _screens,
            _skins);

        _screens.TransitionTo(gameplay);
        return true;
    }

    private void ReloadLibrary(bool selectDefaultIfNeeded)
    {
        _allSongs.Clear();
        _failedCoverSongIds.Clear();
        List<LibrarySongEntry> saved = _store.LoadAllSongs();
        _allSongs.AddRange(saved);

        _demoEntry.BestScores = _store.LoadDemoScores();
        _demoEntry.ScoreHistoryById = _store.LoadDemoScoreHistory();
        _allSongs.Add(_demoEntry);

        ApplySearchFilter();

        if (selectDefaultIfNeeded || GetSelectedSong() is null)
        {
            LibrarySongEntry initial = _allSongs.Count > 0 ? _allSongs[0] : _demoEntry;
            SelectSong(initial, startPreview: false);
        }
    }

    private void ApplySearchFilter()
    {
        _filteredSongs.Clear();
        string q = _searchQuery.Trim();

        for (int i = 0; i < _allSongs.Count; i++)
        {
            LibrarySongEntry entry = _allSongs[i];
            if (string.IsNullOrEmpty(q) ||
                entry.Metadata.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                entry.Metadata.Artist.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filteredSongs.Add(entry);
            }
        }

        switch (_sortMode)
        {
            case LibrarySortMode.Title:
                _filteredSongs.Sort(static (a, b) =>
                    StringComparer.OrdinalIgnoreCase.Compare(a.Metadata.Title, b.Metadata.Title));
                break;
            case LibrarySortMode.Bpm:
                _filteredSongs.Sort(static (a, b) =>
                    b.Metadata.MaxBpm.CompareTo(a.Metadata.MaxBpm));
                break;
            case LibrarySortMode.Stars:
                _filteredSongs.Sort(static (a, b) =>
                {
                    double sa = GetMaxStarRating(a);
                    double sb = GetMaxStarRating(b);
                    return sb.CompareTo(sa);
                });
                break;
        }
    }

    private static double GetMaxStarRating(LibrarySongEntry entry)
    {
        IReadOnlyList<Beatmap> maps = entry.GetOrderedBeatmaps();
        double max = 0.0;
        for (int i = 0; i < maps.Count; i++)
        {
            if (maps[i].StarRating > max)
                max = maps[i].StarRating;
        }
        return max;
    }

    private static string FormatSortModeLabel(LibrarySortMode mode) => mode switch
    {
        LibrarySortMode.Title => "Título",
        LibrarySortMode.Bpm => "BPM",
        LibrarySortMode.Stars => "Estrelas",
        _ => "Recentes"
    };

    private LibrarySongEntry? GetSelectedSong()
    {
        for (int i = 0; i < _allSongs.Count; i++)
        {
            if (string.Equals(_allSongs[i].Metadata.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
                return _allSongs[i];
        }

        return _allSongs.Count > 0 ? _allSongs[0] : null;
    }

    private void SelectSong(LibrarySongEntry entry, bool startPreview = true)
    {
        bool changed = !string.Equals(_selectedSongId, entry.Metadata.SongId, StringComparison.OrdinalIgnoreCase);
        _selectedSongId = entry.Metadata.SongId;
        _pendingLaunchOnDecode = false;
        if (changed)
        {
            _osuDiffScrollOffset = 0f;
            _rightScrollOffset = 0f;
            _rightTargetScrollOffset = 0f;
        }

        IReadOnlyList<Beatmap> maps = entry.GetOrderedBeatmaps();
        bool isMultiDiff = entry.Metadata.IsImportedOsu || maps.Count > 3;
        if (isMultiDiff)
        {
            if (changed || _selectedBeatmapIndex < 0 || _selectedBeatmapIndex >= maps.Count)
            {
                // Default to Normal (~3★) on 8-tier generated sets, or middle diff on imported .osz sets
                _selectedBeatmapIndex = entry.Metadata.IsImportedOsu
                    ? Math.Clamp(maps.Count / 2, 0, Math.Max(0, maps.Count - 1))
                    : Math.Clamp(1, 0, Math.Max(0, maps.Count - 1));
            }
            if (_selectedBeatmapIndex < maps.Count)
                _selectedDifficulty = maps[_selectedBeatmapIndex].Difficulty;
        }
        else
        {
            if (!entry.Beatmaps.ContainsKey(_selectedDifficulty))
            {
                if (entry.Beatmaps.ContainsKey(DifficultyPreset.Normal))
                    _selectedDifficulty = DifficultyPreset.Normal;
                else if (entry.Beatmaps.Count > 0)
                    _selectedDifficulty = entry.Beatmaps.Keys.First();
            }

            _selectedBeatmapIndex = 0;
            for (int i = 0; i < maps.Count; i++)
            {
                if (maps[i].Difficulty == _selectedDifficulty)
                {
                    _selectedBeatmapIndex = i;
                    break;
                }
            }
        }

        if (!string.Equals(_blurredSongId, entry.Metadata.SongId, StringComparison.OrdinalIgnoreCase))
        {
            _hasBlurredBg = false;
            _blurDirty = true;
        }
        else
        {
            _blurDirty = false;
        }

        if (startPreview)
        {
            _userRequestedPreview = true;
            _previewPaused = false;
            StartPreviewForSong(entry);
        }
        else if (changed)
        {
            CancelPendingPreviewDecode();
            _audio.StopPreview();
            _previewStartedForCurrent = false;
            _previewPaused = false;
        }
    }

    private Beatmap? ResolveBeatmapForSelectedDifficulty(LibrarySongEntry entry)
    {
        IReadOnlyList<Beatmap> maps = entry.GetOrderedBeatmaps();
        if (entry.Metadata.IsImportedOsu || maps.Count > 3)
        {
            if (maps.Count == 0)
                return null;
            int idx = Math.Clamp(_selectedBeatmapIndex, 0, maps.Count - 1);
            return maps[idx];
        }

        if (entry.Beatmaps.TryGetValue(_selectedDifficulty, out Beatmap? selected))
            return selected;

        if (entry.Beatmaps.TryGetValue(DifficultyPreset.Normal, out Beatmap? normal))
            return normal;

        return maps.Count > 0 ? maps[0] : null;
    }

    private void ToggleMenuMusicPlayback(LibrarySongEntry entry)
    {
        if (_previewStartedForCurrent && !_previewPaused && _audio.Mixer.IsMusicPlaying)
        {
            _audio.Mixer.Pause();
            _audio.Clock.Pause();
            _previewPaused = true;
            return;
        }

        if (_previewStartedForCurrent && _previewPaused)
        {
            _audio.Mixer.Play();
            _audio.Clock.Resume();
            _previewPaused = false;
            return;
        }

        _userRequestedPreview = true;
        _previewPaused = false;
        StartPreviewForSong(entry);
    }

    private void StartPreviewForSong(LibrarySongEntry entry)
    {
        _previewPaused = false;
        if (TryGetSongAudio(entry, out float[] pcm, out int sampleRate))
        {
            CancelPendingPreviewDecode();
            double startMs = Math.Clamp(entry.Metadata.PreviewTimeMs, 0.0, Math.Max(0.0, entry.Metadata.DurationMs - 2000.0));
            _audio.PlayPreview(pcm, sampleRate, startMs);
            _previewStartedForCurrent = true;
            return;
        }

        _previewStartedForCurrent = false;
        _audio.StopPreview();
        BeginAsyncPreviewDecode(entry);
    }

    private bool TryGetSongAudio(LibrarySongEntry entry, out float[] stereoPcm, out int sampleRate)
    {
        if (entry.IsBuiltInDemo)
        {
            stereoPcm = _demoBundle.StereoPcm48000;
            sampleRate = _demoBundle.SampleRate;
            return true;
        }

        if (_audioCache.TryGetValue(entry.Metadata.SongId, out CachedSongAudio? cached))
        {
            stereoPcm = cached.StereoPcm;
            sampleRate = cached.SampleRate;
            return true;
        }

        stereoPcm = Array.Empty<float>();
        sampleRate = _audio.SampleRate;
        return false;
    }

    private void BeginAsyncPreviewDecode(LibrarySongEntry entry)
    {
        if (entry.IsBuiltInDemo || string.IsNullOrWhiteSpace(entry.AudioFilePath))
            return;

        lock (_previewLock)
        {
            if (string.Equals(_decodingSongId, entry.Metadata.SongId, StringComparison.OrdinalIgnoreCase) &&
                _previewCts is not null &&
                !_previewCts.IsCancellationRequested)
            {
                return;
            }

            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _previewCts = new CancellationTokenSource();
            _decodingSongId = entry.Metadata.SongId;
            _pendingPreviewResult = null;
        }

        CancellationToken token = _previewCts.Token;
        string songId = entry.Metadata.SongId;
        string audioPath = entry.AudioFilePath;
        int targetRate = _audio.SampleRate;

        _ = Task.Run(() =>
        {
            try
            {
                if (token.IsCancellationRequested)
                    return;

                DecodedMp3 decoded = Mp3Decoder.Decode(audioPath, targetRate);
                if (token.IsCancellationRequested)
                    return;

                lock (_previewLock)
                {
                    if (!token.IsCancellationRequested)
                        _pendingPreviewResult = new PreviewDecodeResult(songId, decoded, null);
                }
            }
            catch (Exception ex)
            {
                lock (_previewLock)
                {
                    if (!token.IsCancellationRequested)
                        _pendingPreviewResult = new PreviewDecodeResult(songId, null, ex.Message);
                }
            }
        }, token);
    }

    private void CancelPendingPreviewDecode()
    {
        lock (_previewLock)
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _previewCts = null;
            _decodingSongId = null;
            _pendingPreviewResult = null;
        }
    }

    private void PollPreviewDecode()
    {
        PreviewDecodeResult? result;
        lock (_previewLock)
        {
            result = _pendingPreviewResult;
            if (result is null)
                return;

            _pendingPreviewResult = null;
            _decodingSongId = null;
        }

        if (result.ErrorMessage is not null)
        {
            if (string.Equals(result.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
            {
                _pendingLaunchOnDecode = false;
                ShowToast($"Erro ao ler áudio: {result.ErrorMessage}", isError: true);
            }
            return;
        }

        if (result.Decoded is { } decoded)
        {
            CacheAudio(
                result.SongId,
                new CachedSongAudio(decoded.StereoPlayback, decoded.PlaybackSampleRate, decoded.MonoDsp44100, null, null));

            if (string.Equals(result.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
            {
                LibrarySongEntry? current = GetSelectedSong();
                if (current is not null)
                {
                    if (_pendingLaunchOnDecode)
                    {
                        _pendingLaunchOnDecode = false;
                        LaunchSelectedGameplay();
                    }
                    else if (_userRequestedPreview)
                    {
                        double startMs = Math.Clamp(current.Metadata.PreviewTimeMs, 0.0, Math.Max(0.0, current.Metadata.DurationMs - 2000.0));
                        _audio.PlayPreview(decoded.StereoPlayback, decoded.PlaybackSampleRate, startMs);
                        _previewStartedForCurrent = true;
                    }
                }
            }
        }
    }

    private void MaintainPreviewLoop()
    {
        if (!_previewStartedForCurrent || _previewPaused || IsBackgroundJobRunning() || _screens.HasOverlay)
            return;

        LibrarySongEntry? entry = GetSelectedSong();
        if (entry is null || !TryGetSongAudio(entry, out _, out _))
            return;

        double durationMs = _audio.Mixer.MusicDurationMs;
        if (durationMs > 2000.0 && !_audio.Mixer.IsMusicPlaying)
        {
            double loopMs = Math.Clamp(entry.Metadata.PreviewTimeMs, 0.0, Math.Max(0.0, durationMs - 2000.0));
            _audio.Mixer.SeekMs(loopMs);
            _audio.Mixer.Play();
            _audio.Clock.SeekTo(loopMs, musicAlreadyStarted: true);
            _audio.Clock.Resume();
        }
    }

    private void HandleDragAndDrop()
    {
        if (!Raylib.IsFileDropped())
            return;

        string[] dropped = Raylib.GetDroppedFiles();
        if (dropped is null || dropped.Length == 0)
            return;

        if (_screens.HasOverlay)
            return;

        if (IsBackgroundJobRunning())
        {
            ShowToast("Aguarde a análise atual terminar.", isError: true);
            return;
        }

        string? importPath = null;
        for (int i = 0; i < dropped.Length; i++)
        {
            string candidate = dropped[i];
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            string ext = Path.GetExtension(candidate);
            bool isSkinFolder = Directory.Exists(candidate)
                && (File.Exists(Path.Combine(candidate, "skin.ini"))
                    || File.Exists(Path.Combine(candidate, "hitcircle.png"))
                    || File.Exists(Path.Combine(candidate, "hitcircle@2x.png"))
                    || File.Exists(Path.Combine(candidate, "cursor.png")));
            bool isSkinIni = Path.GetFileName(candidate).Equals("skin.ini", StringComparison.OrdinalIgnoreCase);
            if (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".osz", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".osu", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".osk", StringComparison.OrdinalIgnoreCase)
                || isSkinFolder
                || isSkinIni)
            {
                importPath = candidate;
                break;
            }
        }

        if (importPath is null)
        {
            string ext = Path.GetExtension(dropped[0]);
            string extLabel = string.IsNullOrWhiteSpace(ext) ? "desconhecido" : ext;
            ShowToast($"Arquivo inválido ({extLabel}): arraste .mp3, .osz, .osu ou skin .osk.", isError: true);
            return;
        }

        DispatchImportByExtension(importPath);
    }

    private void OpenImportFileDialog()
    {
        if (IsBackgroundJobRunning())
            return;

        // Open built-in zero-Alt+Tab in-game file browser directly over the game screen!
        if (_importBrowser is not null)
        {
            _importBrowser.Configure(
                ImportBrowserFilter.AllSupported,
                "Importar Músicas (.mp3), Mapas osu! (.osz / .osu) ou Skins (.osk)",
                DispatchImportByExtension,
                () => _screens.CloseOverlay(),
                getFocusMode: () => _selectedFocusMode,
                onFocusModeChanged: mode => _selectedFocusMode = mode);
            _screens.OpenOverlay(_importBrowser);
            return;
        }

        string? filePath = NativeFileDialog.OpenMp3FileDialog();
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        string ext = Path.GetExtension(filePath);
        bool isSkinIni = Path.GetFileName(filePath).Equals("skin.ini", StringComparison.OrdinalIgnoreCase);
        if (!ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".osz", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".osu", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".osk", StringComparison.OrdinalIgnoreCase)
            && !isSkinIni)
        {
            ShowToast("Formato inválido: selecione um arquivo .mp3, .osz, .osu ou .osk.", isError: true);
            return;
        }

        DispatchImportByExtension(filePath);
    }

    private void DispatchImportByExtension(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        bool isSkin = ext.Equals(".osk", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(filePath).Equals("skin.ini", StringComparison.OrdinalIgnoreCase)
            || (Directory.Exists(filePath) && File.Exists(Path.Combine(filePath, "skin.ini")));

        if (isSkin)
        {
            ImportSkinImmediate(filePath);
            return;
        }

        if (ext.Equals(".osz", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".osu", StringComparison.OrdinalIgnoreCase))
        {
            StartImportOszPipeline(filePath);
        }
        else
        {
            StartImportPipeline(filePath);
        }
    }

    private void ImportSkinImmediate(string sourcePath)
    {
        if (_skins is null)
        {
            ShowToast("Gerenciador de skins indisponível.", isError: true);
            return;
        }

        try
        {
            InstalledSkinInfo imported = _skins.ImportAndActivate(sourcePath);
            _settings.ActiveSkinId = imported.SkinId;
            try { _store.SaveSettings(_settings); } catch { }
            _audio.Mixer.TriggerHitsound(SoundEffectId.HitNormal);
            ShowToast($"Skin '{imported.DisplayName}' importada e ativada!", isError: false);
        }
        catch (Exception ex)
        {
            ShowToast($"Falha ao importar skin .osk: {TrimErrorMessage(ex.Message)}", isError: true);
        }
    }

    private void StartImportOszPipeline(string sourcePath)
    {
        if (IsBackgroundJobRunning())
            return;

        CancelPendingPreviewDecode();
        _audio.StopPreview();

        var job = new BackgroundJobState
        {
            Kind = JobKind.ImportOsz,
            SourcePath = sourcePath,
            StageName = "Lendo pacote osu!...",
            Progress01 = 0.05f
        };

        lock (_jobLock)
            _activeJob = job;

        int targetRate = _audio.SampleRate;

        _ = Task.Run(() =>
        {
            try
            {
                ImportedOszBundle bundle = OszImporter.Import(
                    sourcePath,
                    targetRate,
                    (stage, prog) => UpdateJobProgress(job, stage, prog));

                lock (_jobLock)
                {
                    job.ImportedOsz = bundle;
                    job.Progress01 = 1f;
                    job.Completed = true;
                }
            }
            catch (Exception ex)
            {
                lock (_jobLock)
                {
                    job.ErrorMessage = $"Falha ao importar mapa osu!: {TrimErrorMessage(ex.Message)}";
                    job.Completed = true;
                }
            }
        });
    }

    private void StartImportPipeline(string sourceMp3Path)
    {
        if (IsBackgroundJobRunning())
            return;

        CancelPendingPreviewDecode();
        _audio.StopPreview();

        var job = new BackgroundJobState
        {
            Kind = JobKind.Import,
            SourcePath = sourceMp3Path,
            StageName = "Decodificando MP3...",
            Progress01 = 0.03f
        };

        lock (_jobLock)
            _activeJob = job;

        int targetRate = _audio.SampleRate;
        int seed = Random.Shared.Next(1, int.MaxValue);
        BeatmapFocusMode focusMode = _selectedFocusMode;

        _ = Task.Run(() =>
        {
            try
            {
                DecodedMp3 decoded = Mp3Decoder.Decode(sourceMp3Path, targetRate);

                UpdateJobProgress(job, "Separando Harmonia / Percussão...", 0.14f);

                BeatmapGenerationResult generated = _pipeline.GenerateFromMonoPcm(
                    decoded.MonoDsp44100,
                    Mp3Decoder.DspSampleRate,
                    seed,
                    p => UpdateJobProgress(job, TranslateStageName(p.StageName), 0.14f + p.Progress01 * 0.82f),
                    focusMode);

                decoded.Metadata.MinBpm = generated.Tempo.MinBpm;
                decoded.Metadata.MaxBpm = generated.Tempo.MaxBpm;
                decoded.Metadata.PreviewTimeMs = generated.Features.ChorusPreviewTimeMs;
                decoded.Metadata.GeneratorVersion = BeatmapGeneratorPipeline.CurrentGeneratorVersion;
                decoded.Metadata.FocusMode = focusMode;

                UpdateJobProgress(job, "Salvando na Biblioteca...", 0.98f);

                lock (_jobLock)
                {
                    job.Decoded = decoded;
                    job.Generated = generated;
                    job.Progress01 = 1f;
                    job.Completed = true;
                }
            }
            catch (Exception ex)
            {
                lock (_jobLock)
                {
                    job.ErrorMessage = ex is Mp3DecodeException
                        ? $"Arquivo inválido ou corrompido: {TrimErrorMessage(ex.Message)}"
                        : $"Falha ao importar música: {TrimErrorMessage(ex.Message)}";
                    job.Completed = true;
                }
            }
        });
    }

    private void StartRegeneratePipeline(LibrarySongEntry entry, BeatmapFocusMode? focusOverride = null)
    {
        if (IsBackgroundJobRunning())
            return;

        if (entry.IsBuiltInDemo)
        {
            ShowToast("A faixa Demo possui mapas fixos de demonstração.", isError: false);
            return;
        }

        if (entry.Metadata.IsImportedOsu)
        {
            ShowToast("Mapas importados do osu! mantêm o mapeamento original.", isError: false);
            return;
        }

        CancelPendingPreviewDecode();
        BeatmapFocusMode focusMode = focusOverride ?? entry.Metadata.FocusMode;
        bool forceReanalyze = entry.Metadata.GeneratorVersion < BeatmapGeneratorPipeline.CurrentGeneratorVersion;
        CachedSongAudio? cached = null;
        if (!forceReanalyze)
            _audioCache.TryGetValue(entry.Metadata.SongId, out cached);
        int targetRate = _audio.SampleRate;
        int newSeed = Random.Shared.Next(1, int.MaxValue);
        string focusLabel = FormatFocusLabel(focusMode);

        var job = new BackgroundJobState
        {
            Kind = JobKind.Regenerate,
            TargetEntry = entry,
            RegeneratedFocusMode = focusMode,
            StageName = cached?.Features is not null
                ? $"Gerando novo layout ({focusLabel})..."
                : $"Reanalisando Áudio ({focusLabel})...",
            Progress01 = 0.05f
        };

        lock (_jobLock)
            _activeJob = job;

        _ = Task.Run(() =>
        {
            try
            {
                if (cached?.Features is not null && cached.Tempo is not null)
                {
                    (Dictionary<DifficultyPreset, Beatmap> newMaps, List<Beatmap> newLadder) = _pipeline.RegenerateFullSetWithSeed(
                        cached.Features,
                        cached.Tempo,
                        newSeed,
                        p => UpdateJobProgress(job, TranslateStageName(p.StageName), p.Progress01),
                        focusMode);

                    lock (_jobLock)
                    {
                        job.RegeneratedBeatmaps = newMaps;
                        job.RegeneratedAllBeatmaps = newLadder;
                        job.Completed = true;
                    }
                    return;
                }

                float[] monoDsp;
                float[]? stereo = cached?.StereoPcm;
                int rate = cached?.SampleRate ?? targetRate;

                if (cached?.MonoDsp44100 is { Length: > 0 })
                {
                    monoDsp = cached.MonoDsp44100;
                }
                else
                {
                    UpdateJobProgress(job, "Decodificando MP3...", 0.08f);
                    DecodedMp3 decoded = Mp3Decoder.Decode(entry.AudioFilePath, targetRate);
                    monoDsp = decoded.MonoDsp44100;
                    stereo = decoded.StereoPlayback;
                    rate = decoded.PlaybackSampleRate;
                }

                BeatmapGenerationResult result = _pipeline.GenerateFromMonoPcm(
                    monoDsp,
                    Mp3Decoder.DspSampleRate,
                    newSeed,
                    p => UpdateJobProgress(job, TranslateStageName(p.StageName), 0.12f + p.Progress01 * 0.86f),
                    focusMode);

                lock (_jobLock)
                {
                    job.RegeneratedBeatmaps = result.Beatmaps;
                    job.RegeneratedAllBeatmaps = result.AllBeatmaps;
                    job.RegeneratedTempo = result.Tempo;
                    job.RegeneratedPreviewMs = result.Features.ChorusPreviewTimeMs;
                    job.RegenCachedAudio = stereo is not null
                        ? new CachedSongAudio(stereo, rate, monoDsp, result.Features, result.Tempo)
                        : null;
                    job.Completed = true;
                }
            }
            catch (Exception ex)
            {
                lock (_jobLock)
                {
                    job.ErrorMessage = $"Falha ao regerar mapas: {TrimErrorMessage(ex.Message)}";
                    job.Completed = true;
                }
            }
        });
    }

    private void PollBackgroundJob()
    {
        BackgroundJobState? finished = null;
        lock (_jobLock)
        {
            if (_activeJob is null || !_activeJob.Completed)
                return;

            finished = _activeJob;
            _activeJob = null;
        }

        if (finished.ErrorMessage is not null)
        {
            ShowToast(finished.ErrorMessage, isError: true);
            if (_userRequestedPreview && GetSelectedSong() is { } current)
                StartPreviewForSong(current);
            return;
        }

        if (finished.Kind == JobKind.Import &&
            finished.Decoded is { } decoded &&
            finished.Generated is { } generated &&
            !string.IsNullOrWhiteSpace(finished.SourcePath))
        {
            try
            {
                LibrarySongEntry saved = _store.SaveImportedSong(
                    finished.SourcePath,
                    decoded.Metadata,
                    decoded.CoverArtBytes,
                    generated.Beatmaps,
                    generated.AllBeatmaps);

                _failedCoverSongIds.Remove(saved.Metadata.SongId);

                CacheAudio(
                    saved.Metadata.SongId,
                    new CachedSongAudio(
                        decoded.StereoPlayback,
                        decoded.PlaybackSampleRate,
                        decoded.MonoDsp44100,
                        generated.Features,
                        generated.Tempo));

                ReloadLibrary(selectDefaultIfNeeded: false);
                SelectSong(saved, startPreview: true);
                _targetScrollOffset = 0f;
                ShowToast($"Importado: {saved.Metadata.Title} ({saved.GetOrderedBeatmaps().Count} diffs · 2★–9★)", isError: false);
            }
            catch (Exception ex)
            {
                ShowToast($"Erro ao salvar na biblioteca: {TrimErrorMessage(ex.Message)}", isError: true);
            }
        }
        else if (finished.Kind == JobKind.ImportOsz && finished.ImportedOsz is { } oszBundle)
        {
            try
            {
                LibrarySongEntry saved = _store.SaveImportedOsz(
                    oszBundle.AudioBytes,
                    oszBundle.AudioExtension,
                    oszBundle.Metadata,
                    oszBundle.CoverArtBytes,
                    oszBundle.Beatmaps);

                _failedCoverSongIds.Remove(saved.Metadata.SongId);

                CacheAudio(
                    saved.Metadata.SongId,
                    new CachedSongAudio(
                        oszBundle.StereoPlayback,
                        oszBundle.PlaybackSampleRate,
                        null,
                        null,
                        null));

                ReloadLibrary(selectDefaultIfNeeded: false);
                SelectSong(saved, startPreview: true);
                _targetScrollOffset = 0f;
                ShowToast($"Mapa osu! importado: {saved.Metadata.Title} ({oszBundle.Beatmaps.Count} diffs)", isError: false);
            }
            catch (Exception ex)
            {
                ShowToast($"Erro ao salvar mapa osu!: {TrimErrorMessage(ex.Message)}", isError: true);
            }
        }
        else if (finished.Kind == JobKind.Regenerate &&
                 finished.TargetEntry is { } entry &&
                 finished.RegeneratedBeatmaps is { } newMaps)
        {
            try
            {
                if (finished.RegeneratedTempo is { } newTempo)
                {
                    entry.Metadata.MinBpm = newTempo.MinBpm;
                    entry.Metadata.MaxBpm = newTempo.MaxBpm;
                }
                if (finished.RegeneratedPreviewMs is { } newPrevMs)
                    entry.Metadata.PreviewTimeMs = newPrevMs;
                entry.Metadata.GeneratorVersion = BeatmapGeneratorPipeline.CurrentGeneratorVersion;
                if (finished.RegeneratedFocusMode is { } newFocus)
                {
                    entry.Metadata.FocusMode = newFocus;
                    _selectedFocusMode = newFocus;
                }

                _store.SaveRegeneratedBeatmaps(entry, newMaps, finished.RegeneratedAllBeatmaps);
                if (finished.RegenCachedAudio is { } regenAudio)
                    CacheAudio(entry.Metadata.SongId, regenAudio);

                if (string.Equals(entry.Metadata.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
                {
                    IReadOnlyList<Beatmap> updatedMaps = entry.GetOrderedBeatmaps();
                    _selectedBeatmapIndex = Math.Clamp(_selectedBeatmapIndex, 0, Math.Max(0, updatedMaps.Count - 1));
                    if (_userRequestedPreview && !_previewPaused && (!_previewStartedForCurrent || !_audio.Mixer.IsMusicPlaying))
                        StartPreviewForSong(entry);
                }

                ShowToast($"Novo layout gerado ({FormatFocusLabel(entry.Metadata.FocusMode)} · {entry.GetOrderedBeatmaps().Count} diffs)!", isError: false);
            }
            catch (Exception ex)
            {
                ShowToast($"Erro ao salvar mapas regerados: {TrimErrorMessage(ex.Message)}", isError: true);
            }
        }
    }

    private void DeleteSongEntry(LibrarySongEntry entry)
    {
        if (entry.IsBuiltInDemo)
            return;

        bool wasSelected = string.Equals(entry.Metadata.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase);
        if (wasSelected)
        {
            CancelPendingPreviewDecode();
            _audio.StopPreview();
            _previewStartedForCurrent = false;
        }

        _store.DeleteSong(entry);
        _audioCache.Remove(entry.Metadata.SongId);
        _failedCoverSongIds.Remove(entry.Metadata.SongId);

        if (_thumbnailCache.Remove(entry.Metadata.SongId, out Texture2D tex) && tex.Id != 0 && Raylib.IsTextureValid(tex))
            Raylib.UnloadTexture(tex);

        ReloadLibrary(selectDefaultIfNeeded: true);
        if (wasSelected && GetSelectedSong() is { } next)
            SelectSong(next, startPreview: _userRequestedPreview);

        ShowToast($"Removido: {entry.Metadata.Title}", isError: false);
    }

    private void HandleKeyboardShortcuts()
    {
        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);

        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.O))
        {
            _openSettings();
            return;
        }

        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.F))
        {
            _searchFocused = true;
            return;
        }

        if (_searchFocused)
        {
            int codepoint;
            while ((codepoint = Raylib.GetCharPressed()) > 0)
            {
                if (_searchQuery.Length < 48 && codepoint >= 32 && codepoint != 127)
                {
                    _searchQuery += char.ConvertFromUtf32(codepoint);
                    ApplySearchFilter();
                    _targetScrollOffset = 0f;
                }
            }

            if ((Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) &&
                _searchQuery.Length > 0)
            {
                _searchQuery = _searchQuery[..^1];
                ApplySearchFilter();
                _targetScrollOffset = 0f;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Escape))
            {
                if (_searchQuery.Length > 0)
                {
                    _searchQuery = string.Empty;
                    ApplySearchFilter();
                }
                else
                {
                    _searchFocused = false;
                }
                return;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Space))
            {
                if (GetSelectedSong() is { } spSong)
                {
                    _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                    ToggleMenuMusicPlayback(spSong);
                }
                return;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Enter))
            {
                _searchFocused = false;
                return;
            }
        }
        else
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Escape) && _onBackToMenu is not null)
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                _onBackToMenu();
                return;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Space))
            {
                if (GetSelectedSong() is { } spSong)
                {
                    _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                    ToggleMenuMusicPlayback(spSong);
                }
                return;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Enter))
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                LaunchSelectedGameplay();
                return;
            }
        }

        if (_filteredSongs.Count > 0)
        {
            int currentIdx = -1;
            for (int i = 0; i < _filteredSongs.Count; i++)
            {
                if (string.Equals(_filteredSongs[i].Metadata.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
                {
                    currentIdx = i;
                    break;
                }
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Down))
            {
                int nextIdx = currentIdx < 0 ? 0 : (currentIdx + 1) % _filteredSongs.Count;
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                SelectSong(_filteredSongs[nextIdx]);
            }
            else if (Raylib.IsKeyPressed(KeyboardKey.Up))
            {
                int prevIdx = currentIdx <= 0 ? _filteredSongs.Count - 1 : currentIdx - 1;
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                SelectSong(_filteredSongs[prevIdx]);
            }
        }

        if (!_searchFocused)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Left))
                StepDifficulty(-1);
            else if (Raylib.IsKeyPressed(KeyboardKey.Right))
                StepDifficulty(1);
        }
    }

    private void StepDifficulty(int delta)
    {
        LibrarySongEntry? entry = GetSelectedSong();
        if (entry is null)
            return;

        IReadOnlyList<Beatmap> maps = entry.GetOrderedBeatmaps();
        if (maps.Count == 0)
            return;

        if (entry.Metadata.IsImportedOsu || maps.Count > 3)
        {
            _selectedBeatmapIndex = ((_selectedBeatmapIndex + delta) % maps.Count + maps.Count) % maps.Count;
            _selectedDifficulty = maps[_selectedBeatmapIndex].Difficulty;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
            EnsureSelectedDifficultyCardVisible(maps.Count);
            return;
        }

        DifficultyPreset[] order = [DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard];
        int idx = Array.IndexOf(order, _selectedDifficulty);
        if (idx < 0)
            idx = 1;

        for (int step = 1; step <= order.Length; step++)
        {
            int nextIdx = ((idx + delta * step) % order.Length + order.Length) % order.Length;
            if (entry.Beatmaps.ContainsKey(order[nextIdx]))
            {
                _selectedDifficulty = order[nextIdx];
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
                return;
            }
        }
    }

    private void RenderTopBar(MenuLayout layout, UiTheme theme, bool blocked)
    {
        UiPrimitives.DrawGlassPanel(layout.TopBar, theme, radius: 14f);

        // Interactive osu!lazer brand emblem (hover expand + click returns to MainMenuScreen!)
        Vector2 mouse = Raylib.GetMousePosition();
        Vector2 emblemCenter = new(layout.TopBar.X + 34f, layout.TopBar.Y + layout.TopBar.Height * 0.5f);
        Rectangle brandHitRect = new(layout.TopBar.X + 8f, layout.TopBar.Y + 6f, 240f, layout.TopBar.Height - 12f);
        bool emblemHover = !blocked && _onBackToMenu is not null && Raylib.CheckCollisionPointRec(mouse, brandHitRect);
        float dt = Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f);
        _emblemHover01 = UiMotion.Damp(_emblemHover01, emblemHover ? 1f : 0f, 0.055f, dt);
        float emblemEase = UiMotion.OutQuint(_emblemHover01);

        if (emblemHover && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onBackToMenu!();
            return;
        }

        float emblemR = 17f + emblemEase * 3.5f + _lastMusicEnergy * 1.4f;
        Raylib.DrawCircleV(emblemCenter, emblemR, UiTheme.WithAlpha(theme.PrimaryAccent, (theme.IsLightMode ? 0.16f : 0.28f) + emblemEase * 0.35f));
        Raylib.DrawRing(emblemCenter, emblemR - 3.2f, emblemR, 0f, 360f, 36, emblemEase > 0.2f ? Color.White : theme.PrimaryAccent);
        DrawPlayTriangle(emblemCenter + new Vector2(1.5f, 0f), 6.5f + emblemEase * 1.1f, emblemEase > 0.2f ? Color.White : theme.SecondaryAccent);

        float titleX = layout.TopBar.X + 62f;
        _fonts.DrawText("OSU DA SHOPEE", new Vector2(titleX, layout.TopBar.Y + 14f), 20, emblemHover ? theme.PrimaryAccent : theme.TextPrimary, bold: true);
        string subTitle = emblemHover ? "← Voltar ao Menu Principal" : theme.DisplayName;
        _fonts.DrawText(subTitle, new Vector2(titleX, layout.TopBar.Y + 38f), 12, emblemHover ? theme.SecondaryAccent : theme.PrimaryAccent, bold: true);

        // Search Box
        Rectangle searchRect = layout.SearchBox;
        bool searchHover = !blocked && Raylib.CheckCollisionPointRec(mouse, searchRect);

        if (!blocked && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            Rectangle clearRect = new(searchRect.X + searchRect.Width - 32f, searchRect.Y + 6f, 26f, searchRect.Height - 12f);
            if (_searchQuery.Length > 0 && Raylib.CheckCollisionPointRec(mouse, clearRect))
            {
                _searchQuery = string.Empty;
                ApplySearchFilter();
                _searchFocused = true;
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            }
            else
            {
                _searchFocused = searchHover;
            }
        }

        Color searchBg = theme.IsLightMode
            ? UiTheme.LerpColor(theme.BackgroundBase, Color.White, 0.55f)
            : UiTheme.LerpColor(theme.BackgroundBase, theme.PanelFill, 0.55f);
        float searchRound = UiPrimitives.ComputeRoundness(searchRect, 10f);
        Raylib.DrawRectangleRounded(searchRect, searchRound, 8, searchBg);
        Raylib.DrawRectangleRoundedLinesEx(
            searchRect,
            searchRound,
            8,
            _searchFocused ? 1.6f : 1.0f,
            _searchFocused ? theme.PrimaryAccent : theme.PanelBorder);

        // Magnifying glass vector icon
        Vector2 magCenter = new(searchRect.X + 18f, searchRect.Y + searchRect.Height * 0.5f - 1f);
        Raylib.DrawCircleLines((int)magCenter.X, (int)magCenter.Y, 5.5f, theme.TextMuted);
        Raylib.DrawLineEx(magCenter + new Vector2(4f, 4f), magCenter + new Vector2(8.5f, 8.5f), 1.8f, theme.TextMuted);

        float textMaxW = searchRect.Width - 68f;
        bool hasQuery = _searchQuery.Length > 0;
        string displayQuery = hasQuery
            ? _fonts.TruncateWithEllipsis(_searchQuery, 15, textMaxW)
            : "Buscar música ou artista...";

        Vector2 qSize = _fonts.MeasureText(displayQuery, 15);
        float qY = searchRect.Y + (searchRect.Height - qSize.Y) * 0.5f;
        _fonts.DrawText(displayQuery, new Vector2(searchRect.X + 34f, qY), 15, hasQuery ? theme.TextPrimary : theme.TextMuted);

        if (_searchFocused && ((int)(_animTimeSec * 2.0) % 2 == 0))
        {
            float caretX = searchRect.X + 34f + (hasQuery ? qSize.X + 2f : 0f);
            Raylib.DrawLineEx(
                new Vector2(caretX, searchRect.Y + 9f),
                new Vector2(caretX, searchRect.Y + searchRect.Height - 9f),
                1.6f,
                theme.PrimaryAccent);
        }

        if (hasQuery)
        {
            _fonts.DrawTextCentered(
                "×",
                new Vector2(searchRect.X + searchRect.Width - 18f, searchRect.Y + searchRect.Height * 0.5f),
                18,
                theme.TextMuted,
                bold: true);
        }

        // Drop zone hint pill
        if (layout.DropHintBadge.Width >= 90f)
        {
            float pulse = 0.55f + 0.45f * MathF.Sin((float)_animTimeSec * 2.2f);
            Color badgeBorder = UiTheme.LerpColor(theme.PanelBorder, theme.PrimaryAccent, 0.35f + 0.25f * pulse);
            float badgeRound = UiPrimitives.ComputeRoundness(layout.DropHintBadge, 10f);
            Raylib.DrawRectangleRounded(
                layout.DropHintBadge,
                badgeRound,
                8,
                UiTheme.WithAlpha(theme.PrimaryAccent, theme.IsLightMode ? 0.08f : 0.11f));
            Raylib.DrawRectangleRoundedLinesEx(layout.DropHintBadge, badgeRound, 8, 1.1f, badgeBorder);

            string hintLabel = layout.DropHintBadge.Width > 185f ? "Arraste .mp3, .osz ou .osk" : "Arraste .mp3/.osz/.osk";
            _fonts.DrawTextCentered(
                hintLabel,
                new Vector2(layout.DropHintBadge.X + layout.DropHintBadge.Width * 0.5f, layout.DropHintBadge.Y + layout.DropHintBadge.Height * 0.5f),
                13,
                theme.PrimaryAccent,
                bold: true);
        }

        // Import button — opens instant in-game file browser (zero Alt+Tab!)
        if (UiPrimitives.DrawButton(
                layout.ImportButton,
                "+ Importar",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: false,
                accentOverride: theme.SecondaryAccent,
                audio: _audio,
                fontSize: 14,
                enabled: !blocked) && !blocked)
        {
            _pendingOpenFileDialog = true;
        }

        // YouTube / Twitter(X) Link Download + Trim button
        if (UiPrimitives.DrawButton(
                layout.LinkButton,
                "+ Link YT / X",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: false,
                accentOverride: theme.PrimaryAccent,
                audio: _audio,
                fontSize: 14,
                enabled: !blocked) && !blocked)
        {
            _audio.StopPreview();
            _previewPaused = true;
            _urlImportOverlay.Configure(
                _selectedFocusMode,
                (mp3Path, chosenFocus) =>
                {
                    _selectedFocusMode = chosenFocus;
                    StartImportPipeline(mp3Path);
                },
                () => _screens.CloseOverlay());
            _screens.OpenOverlay(_urlImportOverlay);
        }

        // Settings button with vector gear icon
        if (UiPrimitives.DrawButton(
                layout.SettingsButton,
                "   Config",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: false,
                audio: _audio,
                fontSize: 15,
                enabled: !blocked) && !blocked)
        {
            _openSettings();
        }
        DrawGearIcon(
            new Vector2(layout.SettingsButton.X + 20f, layout.SettingsButton.Y + layout.SettingsButton.Height * 0.5f),
            6.2f,
            theme.PrimaryAccent);
    }

    private void RenderLeftLibrary(MenuLayout layout, UiTheme theme, bool blocked)
    {
        UiPrimitives.DrawGlassPanel(layout.LeftPanel, theme, radius: 16f);

        float pad = 16f;
        _fonts.DrawText(
            "BIBLIOTECA",
            new Vector2(layout.LeftPanel.X + pad, layout.LeftPanel.Y + 15f),
            14,
            theme.TextMuted,
            bold: true);

        string sortLabel = $"↕ {FormatSortModeLabel(_sortMode)}";
        float sortW = _fonts.MeasureText(sortLabel, 11, bold: true).X + 18f;
        string countText = _filteredSongs.Count == 1 ? "1 faixa" : $"{_filteredSongs.Count} faixas";
        float countW = _fonts.MeasureText(countText, 12, bold: true).X;
        Rectangle sortBtn = new(layout.LeftPanel.X + layout.LeftPanel.Width - pad - countW - sortW - 10f, layout.LeftPanel.Y + 10f, sortW, 24f);
        if (UiPrimitives.DrawButton(
                sortBtn,
                sortLabel,
                _fonts,
                theme,
                isSelected: _sortMode != LibrarySortMode.Recent,
                audio: _audio,
                fontSize: 11,
                enabled: !blocked) && !blocked)
        {
            _sortMode = (LibrarySortMode)(((int)_sortMode + 1) % 4);
            ApplySearchFilter();
            _targetScrollOffset = 0f;
        }

        _fonts.DrawTextRight(
            countText,
            new Vector2(layout.LeftPanel.X + layout.LeftPanel.Width - pad, layout.LeftPanel.Y + 15f),
            12,
            theme.PrimaryAccent,
            bold: true);

        Rectangle listRect = new(
            layout.LeftPanel.X + 12f,
            layout.LeftPanel.Y + 44f,
            layout.LeftPanel.Width - 24f,
            MathF.Max(40f, layout.LeftPanel.Height - 56f));

        const float cardH = 82f;
        const float cardGap = 10f;
        float contentHeight = _filteredSongs.Count > 0
            ? _filteredSongs.Count * cardH + (_filteredSongs.Count - 1) * cardGap
            : 0f;
        float maxScroll = MathF.Max(0f, contentHeight - listRect.Height);

        Vector2 mouse = Raylib.GetMousePosition();
        if (!blocked && Raylib.CheckCollisionPointRec(mouse, listRect))
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _targetScrollOffset = Math.Clamp(_targetScrollOffset - wheel * 52f, 0f, maxScroll);
        }
        _targetScrollOffset = Math.Clamp(_targetScrollOffset, 0f, maxScroll);
        _scrollOffset = Math.Clamp(_scrollOffset, 0f, maxScroll);

        bool inListViewport = !blocked && Raylib.CheckCollisionPointRec(mouse, listRect);

        Raylib.BeginScissorMode(
            (int)MathF.Floor(listRect.X),
            (int)MathF.Floor(listRect.Y),
            Math.Max(1, (int)MathF.Ceiling(listRect.Width)),
            Math.Max(1, (int)MathF.Ceiling(listRect.Height)));

        LibrarySongEntry? pendingDelete = null;
        LibrarySongEntry? pendingSelect = null;
        if (_filteredSongs.Count == 0)
        {
            _fonts.DrawTextCentered(
                "Nenhuma faixa encontrada",
                new Vector2(listRect.X + listRect.Width * 0.5f, listRect.Y + listRect.Height * 0.44f),
                16,
                theme.TextMuted);
            _fonts.DrawTextCentered(
                "Limpe a busca ou arraste um .mp3",
                new Vector2(listRect.X + listRect.Width * 0.5f, listRect.Y + listRect.Height * 0.44f + 26f),
                13,
                theme.TextMuted);
        }
        else
        {
            bool hasScrollbar = maxScroll > 2f;
            float cardW = listRect.Width - (hasScrollbar ? 10f : 0f);

            for (int i = 0; i < _filteredSongs.Count; i++)
            {
                float cardY = listRect.Y + i * (cardH + cardGap) - _scrollOffset;
                if (cardY + cardH < listRect.Y - 4f || cardY > listRect.Y + listRect.Height + 4f)
                    continue;

                LibrarySongEntry entry = _filteredSongs[i];
                Rectangle cardRect = new(listRect.X, cardY, cardW, cardH);
                bool isSelected = string.Equals(entry.Metadata.SongId, _selectedSongId, StringComparison.OrdinalIgnoreCase);
                bool cardHovered = inListViewport && Raylib.CheckCollisionPointRec(mouse, cardRect);

                CardClickAction action = RenderSongCard(cardRect, entry, isSelected, cardHovered, inListViewport, theme, blocked, mouse);
                if (action == CardClickAction.Delete)
                    pendingDelete = entry;
                else if (action == CardClickAction.Select)
                    pendingSelect = entry;
            }
        }

        Raylib.EndScissorMode();

        if (pendingDelete is not null)
        {
            DeleteSongEntry(pendingDelete);
        }
        else if (pendingSelect is not null)
        {
            _searchFocused = false;
            SelectSong(pendingSelect);
        }

        if (maxScroll > 2f)
        {
            float barTrackH = listRect.Height - 8f;
            float thumbH = Math.Clamp((listRect.Height / contentHeight) * barTrackH, 28f, barTrackH);
            float thumbY = listRect.Y + 4f + (_scrollOffset / maxScroll) * (barTrackH - thumbH);
            float trackX = listRect.X + listRect.Width - 5f;
            Raylib.DrawRectangleRounded(new Rectangle(trackX, listRect.Y + 4f, 4f, barTrackH), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.35f));
            Raylib.DrawRectangleRounded(new Rectangle(trackX, thumbY, 4f, thumbH), 0.5f, 4, theme.PrimaryAccent);
        }
    }

    private CardClickAction RenderSongCard(
        Rectangle rect,
        LibrarySongEntry entry,
        bool isSelected,
        bool isHovered,
        bool inListViewport,
        UiTheme theme,
        bool blocked,
        Vector2 mouse)
    {
        float slideShift = isSelected ? 6f : (isHovered ? 3f : 0f);
        Rectangle drawRect = new(rect.X + slideShift, rect.Y, MathF.Max(60f, rect.Width - slideShift), rect.Height);
        float roundness = UiPrimitives.ComputeRoundness(drawRect, 12f);
        Color fill = isSelected
            ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, theme.IsLightMode ? 0.14f : 0.24f)
            : (isHovered
                ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, theme.IsLightMode ? 0.06f : 0.11f)
                : UiTheme.LerpColor(theme.BackgroundBase, theme.PanelFill, 0.56f));

        Color border = isSelected
            ? theme.PrimaryAccent
            : (isHovered ? UiTheme.WithAlpha(theme.PrimaryAccent, 0.65f) : UiTheme.WithAlpha(theme.PanelBorder, 0.55f));

        Raylib.DrawRectangleRounded(drawRect, roundness, 10, fill);
        Raylib.DrawRectangleRoundedLinesEx(drawRect, roundness, 10, isSelected ? 1.8f : 1.0f, border);

        if (isSelected)
        {
            Raylib.DrawRectangleRounded(
                new Rectangle(drawRect.X + 4f, drawRect.Y + 11f, 4.5f, drawRect.Height - 22f),
                0.5f,
                4,
                theme.PrimaryAccent);
        }

        // Square cover thumbnail or sleek vinyl emblem
        Rectangle thumbRect = new(drawRect.X + 14f, drawRect.Y + 11f, 60f, 60f);
        DrawCoverThumbnail(thumbRect, entry, theme, spinWhenPlaying: false);

        float textX = thumbRect.X + thumbRect.Width + 12f;
        Rectangle deleteRect = new(drawRect.X + drawRect.Width - 32f, drawRect.Y + 10f, 24f, 24f);
        bool showDelete = !entry.IsBuiltInDemo && (isHovered || isSelected);
        float titleMaxW = MathF.Max(40f, drawRect.Width - (textX - drawRect.X) - (showDelete ? 40f : 14f));

        string safeTitle = _fonts.TruncateWithEllipsis(
            string.IsNullOrWhiteSpace(entry.Metadata.Title) ? "Sem Título" : entry.Metadata.Title,
            16,
            titleMaxW,
            bold: true);
        _fonts.DrawText(safeTitle, new Vector2(textX, drawRect.Y + 11f), 16, theme.TextPrimary, bold: true);

        string safeArtist = _fonts.TruncateWithEllipsis(
            string.IsNullOrWhiteSpace(entry.Metadata.Artist) ? "Artista Desconhecido" : entry.Metadata.Artist,
            13,
            titleMaxW);
        _fonts.DrawText(safeArtist, new Vector2(textX, drawRect.Y + 32f), 13, theme.TextMuted);

        // Bottom badges: BPM + Duration + Source tag
        string bpmLabel = FormatBpmLabel(entry.Metadata);
        string durLabel = ScreenUiHelper.FormatClockMmSs(entry.Metadata.DurationMs);
        float badgeY = drawRect.Y + 54f;

        Vector2 bpmSize = _fonts.MeasureText(bpmLabel, 11, bold: true);
        float bpmPillW = bpmSize.X + 14f;
        Rectangle bpmPill = new(textX, badgeY, bpmPillW, 20f);
        Raylib.DrawRectangleRounded(bpmPill, 0.45f, 6, UiTheme.WithAlpha(theme.PrimaryAccent, theme.IsLightMode ? 0.14f : 0.22f));
        _fonts.DrawTextCentered(bpmLabel, new Vector2(bpmPill.X + bpmPillW * 0.5f, bpmPill.Y + 10f), 11, theme.IsLightMode ? theme.TextPrimary : theme.TextPrimary, bold: true);

        _fonts.DrawText(durLabel, new Vector2(textX + bpmPillW + 8f, badgeY + 3f), 12, theme.TextMuted);

        string sourceTag = entry.IsBuiltInDemo ? "DEMO" : (entry.Metadata.IsImportedOsu ? "OSU!" : $"IA v{entry.Metadata.GeneratorVersion}");
        Color tagCol = entry.IsBuiltInDemo ? theme.EasyColor : (entry.Metadata.IsImportedOsu ? theme.SecondaryAccent : theme.PrimaryAccent);
        float tagW = _fonts.MeasureText(sourceTag, 11, bold: true).X + 14f;
        Rectangle tagPill = new(drawRect.X + drawRect.Width - tagW - 12f, badgeY, tagW, 20f);
        Raylib.DrawRectangleRounded(tagPill, 0.45f, 6, UiTheme.WithAlpha(tagCol, theme.IsLightMode ? 0.15f : 0.24f));
        Raylib.DrawRectangleRoundedLinesEx(tagPill, 0.45f, 6, 1f, UiTheme.WithAlpha(tagCol, 0.65f));
        _fonts.DrawTextCentered(sourceTag, new Vector2(tagPill.X + tagW * 0.5f, tagPill.Y + 10f), 11, theme.IsLightMode ? theme.TextPrimary : Color.White, bold: true);

        if (showDelete)
        {
            bool delHovered = !blocked && inListViewport && Raylib.CheckCollisionPointRec(mouse, deleteRect);
            Color delCol = delHovered
                ? (theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(244, 63, 94, 255))
                : theme.TextMuted;
            if (delHovered)
                Raylib.DrawRectangleRounded(deleteRect, 0.4f, 6, UiTheme.WithAlpha(delCol, 0.18f));

            _fonts.DrawTextCentered(
                "×",
                new Vector2(deleteRect.X + deleteRect.Width * 0.5f, deleteRect.Y + deleteRect.Height * 0.5f),
                17,
                delCol,
                bold: true);

            if (!blocked && delHovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                return CardClickAction.Delete;
            }
        }

        if (!blocked && isHovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return CardClickAction.Select;
        }

        return CardClickAction.None;
    }

    private void RenderRightDetails(MenuLayout layout, UiTheme theme, bool blocked)
    {
        UiPrimitives.DrawGlassPanel(layout.RightPanel, theme, radius: 18f);

        LibrarySongEntry? entry = GetSelectedSong();
        if (entry is null)
            return;

        Beatmap? activeMap = ResolveBeatmapForSelectedDifficulty(entry);
        PlayScoreRecord? activeBest = activeMap is not null ? entry.GetBestScore(activeMap) : null;
        float pad = layout.IsCompact ? 16f : 24f;
        float btnH = 56f;
        float actionY = layout.RightPanel.Y + layout.RightPanel.Height - btnH - pad;

        Rectangle rightViewport = new(
            layout.RightPanel.X + 4f,
            layout.RightPanel.Y + 10f,
            layout.RightPanel.Width - 8f,
            MathF.Max(80f, actionY - 12f - (layout.RightPanel.Y + 10f)));

        float maxRightScroll = MathF.Max(0f, _lastRightContentHeight - rightViewport.Height);
        Vector2 mouse = Raylib.GetMousePosition();
        bool inRightViewport = !blocked && Raylib.CheckCollisionPointRec(mouse, rightViewport);

        float innerX = layout.RightPanel.X + pad;
        float innerW = layout.RightPanel.Width - pad * 2f - (maxRightScroll > 2f ? 10f : 0f);
        float contentStartY = rightViewport.Y + 10f;
        float y = contentStartY - _rightScrollOffset;

        Raylib.BeginScissorMode(
            (int)MathF.Floor(rightViewport.X),
            (int)MathF.Floor(rightViewport.Y),
            Math.Max(1, (int)MathF.Ceiling(rightViewport.Width)),
            Math.Max(1, (int)MathF.Ceiling(rightViewport.Height)));

        bool childBlocked = blocked || !inRightViewport;

        // 1. Cinematic Hero Banner Card (Cover Art + Big Title + Metadata Pills + Personal Best Showcase!)
        float heroH = layout.IsCompact ? 148f : 178f;
        Rectangle heroCard = new(innerX, y, innerW, heroH);
        float heroRound = UiPrimitives.ComputeRoundness(heroCard, 16f);
        Color heroBg = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, theme.PrimaryAccent, 0.06f)
            : new Color((byte)6, (byte)10, (byte)20, (byte)155);
        Raylib.DrawRectangleRounded(heroCard, heroRound, 10, heroBg);
        Raylib.DrawRectangleGradientH(
            (int)MathF.Round(heroCard.X + 2f),
            (int)MathF.Round(heroCard.Y + 2f),
            Math.Max(1, (int)MathF.Round(heroCard.Width * 0.55f)),
            Math.Max(1, (int)MathF.Round(heroCard.Height - 4f)),
            UiTheme.WithAlpha(theme.PrimaryAccent, theme.IsLightMode ? 0.08f : 0.13f),
            UiTheme.WithAlpha(theme.PrimaryAccent, 0f));
        Raylib.DrawRectangleRoundedLinesEx(heroCard, heroRound, 10, 1.15f, UiTheme.WithAlpha(theme.PanelBorder, 0.55f));

        float coverPad = 14f;
        float coverSize = heroH - coverPad * 2f;
        Rectangle heroCover = new(heroCard.X + coverPad, heroCard.Y + coverPad, coverSize, coverSize);
        DrawCoverThumbnail(heroCover, entry, theme, spinWhenPlaying: _audio.Mixer.IsMusicPlaying);
        Raylib.DrawRectangleRoundedLinesEx(heroCover, UiPrimitives.ComputeRoundness(heroCover, 12f), 10, 1.6f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.72f));

        // Right-side Personal Best Showcase inside Hero Banner (always visible even in Windowed mode!)
        float pbW = Math.Clamp(innerW * 0.25f, 185f, 260f);
        Rectangle pbRect = new(heroCard.X + heroCard.Width - coverPad - pbW, heroCard.Y + coverPad, pbW, coverSize);

        float metaX = heroCover.X + coverSize + 18f;
        float metaRight = pbRect.X - 16f;
        float metaW = MathF.Max(120f, metaRight - metaX);

        int titleSize = layout.IsCompact ? 24 : 32;
        string safeTitle = _fonts.TruncateWithEllipsis(
            string.IsNullOrWhiteSpace(entry.Metadata.Title) ? "Sem Título" : entry.Metadata.Title,
            titleSize,
            metaW,
            bold: true);
        _fonts.DrawText(safeTitle, new Vector2(metaX, heroCard.Y + coverPad + 4f), titleSize, theme.TextPrimary, bold: true);

        bool albumMentionsMapper = !string.IsNullOrWhiteSpace(entry.Metadata.Album) &&
            entry.Metadata.Album.Contains("Mapped by", StringComparison.OrdinalIgnoreCase);
        string artistAlbum = string.IsNullOrWhiteSpace(entry.Metadata.Album) || albumMentionsMapper
            ? entry.Metadata.Artist
            : $"{entry.Metadata.Artist}  ·  {entry.Metadata.Album}";
        if (string.IsNullOrWhiteSpace(artistAlbum))
            artistAlbum = "Artista Desconhecido";
        string safeArtist = _fonts.TruncateWithEllipsis(artistAlbum, layout.IsCompact ? 15 : 17, metaW);
        _fonts.DrawText(safeArtist, new Vector2(metaX, heroCard.Y + coverPad + (layout.IsCompact ? 36f : 48f)), layout.IsCompact ? 15 : 17, theme.TextMuted);

        if (activeMap is not null && !string.IsNullOrWhiteSpace(activeMap.Creator))
        {
            _fonts.DrawText(
                _fonts.TruncateWithEllipsis($"Mapeado por {activeMap.Creator}", 13, metaW),
                new Vector2(metaX, heroCard.Y + coverPad + (layout.IsCompact ? 60f : 76f)),
                13,
                UiTheme.WithAlpha(theme.PrimaryAccent, 0.92f),
                bold: true);
        }

        // Crisp high-contrast metadata pills at bottom of hero info (live-scaled by PlaybackSpeed!)
        float speed = _settings.PlaybackSpeed;
        bool isRateModded = MathF.Abs(speed - 1.0f) > 0.01f;
        float pillsY = heroCard.Y + heroCard.Height - coverPad - 30f;
        float px = metaX;
        px += DrawInfoPill(px, pillsY, FormatBpmLabel(entry.Metadata, speed), theme.PrimaryAccent, theme) + 8f;
        px += DrawInfoPill(px, pillsY, ScreenUiHelper.FormatClockMmSs(entry.Metadata.DurationMs / speed), theme.SecondaryAccent, theme) + 8f;
        if (activeMap is not null)
        {
            double effSr = GetEffectiveStarRating(activeMap, speed);
            px += DrawInfoPill(px, pillsY, $"★ {effSr:F2}", GetStarTierColor(effSr, theme), theme) + 8f;
        }
        if (isRateModded && px + 95f < metaRight)
        {
            px += DrawInfoPill(px, pillsY, $"VEL {speed:F2}x", new Color(251, 146, 60, 255), theme) + 8f;
        }
        if (_settings.AutoplayEnabled && px + 95f < metaRight)
        {
            px += DrawInfoPill(px, pillsY, "AUTOPLAY", new Color(0x66, 0xCC, 0xFF, 255), theme) + 8f;
        }
        else if (_settings.ActiveMods != GameplayMods.None && px + 70f < metaRight)
        {
            string modPillText = ModHelper.FormatBadgeString(_settings.ActiveMods, _settings.NoFailEnabled, false, 1.0);
            px += DrawInfoPill(px, pillsY, modPillText, theme.SecondaryAccent, theme) + 8f;
        }
        string modeTag = entry.IsBuiltInDemo ? "DEMO" : (entry.Metadata.IsImportedOsu ? "MAPA OSU!" : $"IA DSP v{entry.Metadata.GeneratorVersion}");
        if (px + 85f < metaRight)
            px += DrawInfoPill(px, pillsY, modeTag, theme.EasyColor, theme) + 8f;
        if (entry.IsCurrentGenerationFavorited && px + 95f < metaRight)
        {
            DrawInfoPill(px, pillsY, "★ FAVORITO", new Color(250, 204, 21, 255), theme);
        }

        RenderPersonalBestShowcase(pbRect, entry, activeBest, activeMap, theme, childBlocked);

        // 2. Interactive Glowing Waveform Scrubber
        float waveY = heroCard.Y + heroCard.Height + (layout.IsCompact ? 14f : 20f);
        float waveH = layout.IsCompact ? 66f : 86f;

        double totalMs = _audio.Mixer.MusicDurationMs > 1.0
            ? _audio.Mixer.MusicDurationMs
            : Math.Max(1.0, entry.Metadata.DurationMs);
        double curMs = _previewStartedForCurrent ? Math.Clamp(_audio.Clock.CurrentTimeMs, 0.0, totalMs) : entry.Metadata.PreviewTimeMs;
        float progress01 = (float)Math.Clamp(curMs / totalMs, 0.0, 1.0);

        bool musicPlayingNow = _previewStartedForCurrent && !_previewPaused && _audio.Mixer.IsMusicPlaying;
        string waveHeader = musicPlayingNow
            ? "PREVIEW DE ÁUDIO  •  clique na forma de onda ou Espaço para pausar"
            : (_previewPaused
                ? "PREVIEW PAUSADO  •  clique em Tocar ou pressione Espaço para retomar"
                : "PREVIEW DE ÁUDIO  •  clique em Tocar ou na forma de onda para ouvir");
        _fonts.DrawText(waveHeader, new Vector2(innerX + 2f, waveY), 12, theme.TextMuted, bold: true);

        string clockText = $"{ScreenUiHelper.FormatClockMmSs(curMs)} / {ScreenUiHelper.FormatClockMmSs(totalMs)}";
        Vector2 clockSize = _fonts.MeasureText(clockText, 13, bold: true);
        _fonts.DrawTextRight(clockText, new Vector2(innerX + innerW - 2f, waveY), 13, theme.PrimaryAccent, bold: true);

        // Pause / Play button for menu preview music right next to the waveform clock!
        float musicBtnW = 94f;
        float musicBtnH = 22f;
        Rectangle musicToggleRect = new(innerX + innerW - clockSize.X - musicBtnW - 14f, waveY - 4f, musicBtnW, musicBtnH);
        string musicBtnLabel = musicPlayingNow ? "|| Pausar" : "> Tocar";
        if (UiPrimitives.DrawButton(
                musicToggleRect,
                musicBtnLabel,
                _fonts,
                theme,
                isPrimary: false,
                isSelected: musicPlayingNow,
                accentOverride: musicPlayingNow ? theme.SecondaryAccent : theme.PrimaryAccent,
                audio: _audio,
                fontSize: 11,
                enabled: !childBlocked) && !childBlocked)
        {
            ToggleMenuMusicPlayback(entry);
        }

        Rectangle waveRect = new(innerX, waveY + 22f, innerW, waveH);
        float? clickedProgress = UiPrimitives.DrawWaveformWidget(
            waveRect,
            entry.Metadata.WaveformPeaks,
            progress01,
            _spectrumBars,
            theme,
            interactable: !childBlocked);
        if (!childBlocked && clickedProgress is { } targetProg)
        {
            _userRequestedPreview = true;
            _previewPaused = false;
            if (TryGetSongAudio(entry, out float[] pcm, out int rate))
            {
                double seekMs = targetProg * totalMs;
                if (!_previewStartedForCurrent)
                {
                    _audio.PlayPreview(pcm, rate, seekMs);
                    _previewStartedForCurrent = true;
                }
                else
                {
                    _audio.Mixer.SeekMs(seekMs);
                    _audio.Mixer.Play();
                    _audio.Clock.SeekTo(seekMs, musicAlreadyStarted: true);
                    _audio.Clock.Resume();
                }
            }
            else
            {
                BeginAsyncPreviewDecode(entry);
            }
        }

        // 3. Difficulty Selector Cards
        float diffY = waveRect.Y + waveRect.Height + (layout.IsCompact ? 14f : 18f);
        float diffH = layout.IsCompact ? 102f : 128f;
        float diffGap = 14f;
        float diffExtraFooterH = 0f;
        IReadOnlyList<Beatmap> orderedMaps = entry.GetOrderedBeatmaps();

        if (entry.Metadata.IsImportedOsu || orderedMaps.Count > 3)
        {
            IReadOnlyList<Beatmap> osuMaps = orderedMaps;
            int visibleCols = Math.Clamp(osuMaps.Count, 1, 3);
            float cardW = (innerW - diffGap * (visibleCols - 1)) / visibleCols;
            _lastDiffCardStride = cardW + diffGap;
            _lastDiffViewportWidth = innerW;

            if (osuMaps.Count <= 3)
            {
                for (int i = 0; i < osuMaps.Count; i++)
                {
                    Beatmap map = osuMaps[i];
                    Rectangle cardRect = new(innerX + i * (cardW + diffGap), diffY, cardW, diffH);
                    PlayScoreRecord? bestScore = entry.GetBestScore(map);
                    bool isSelected = i == Math.Clamp(_selectedBeatmapIndex, 0, osuMaps.Count - 1);

                    if (RenderCustomDifficultyCard(cardRect, map, bestScore, isSelected, theme, childBlocked) && !childBlocked)
                    {
                        _selectedBeatmapIndex = i;
                        _selectedDifficulty = map.Difficulty;
                        _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                        activeMap = map;
                    }
                }
            }
            else
            {
                diffExtraFooterH = 20f;
                Rectangle stripViewport = new(innerX, diffY, innerW, diffH);
                float totalW = osuMaps.Count * cardW + (osuMaps.Count - 1) * diffGap;
                float maxScroll = MathF.Max(0f, totalW - innerW);
                bool inStrip = !childBlocked && Raylib.CheckCollisionPointRec(mouse, stripViewport);
                if (inStrip)
                {
                    float wheel = Raylib.GetMouseWheelMove();
                    if (MathF.Abs(wheel) > 0.01f)
                        _osuDiffScrollOffset = Math.Clamp(_osuDiffScrollOffset - wheel * 80f, 0f, maxScroll);
                }
                _osuDiffScrollOffset = Math.Clamp(_osuDiffScrollOffset, 0f, maxScroll);

                // Intersect horizontal strip scissor with outer rightViewport scissor!
                int scX = (int)MathF.Max(rightViewport.X, MathF.Floor(stripViewport.X - 4f));
                int scY = (int)MathF.Max(rightViewport.Y, MathF.Floor(stripViewport.Y - 6f));
                int scR = (int)MathF.Min(rightViewport.X + rightViewport.Width, MathF.Ceiling(stripViewport.X + stripViewport.Width + 4f));
                int scB = (int)MathF.Min(rightViewport.Y + rightViewport.Height, MathF.Ceiling(stripViewport.Y + stripViewport.Height + 10f));
                if (scR > scX && scB > scY)
                {
                    Raylib.BeginScissorMode(scX, scY, scR - scX, scB - scY);
                    for (int i = 0; i < osuMaps.Count; i++)
                    {
                        Beatmap map = osuMaps[i];
                        Rectangle cardRect = new(innerX + i * (cardW + diffGap) - _osuDiffScrollOffset, diffY, cardW, diffH);
                        if (cardRect.X + cardRect.Width < stripViewport.X - 6f || cardRect.X > stripViewport.X + stripViewport.Width + 6f)
                            continue;

                        PlayScoreRecord? bestScore = entry.GetBestScore(map);
                        bool isSelected = i == Math.Clamp(_selectedBeatmapIndex, 0, osuMaps.Count - 1);
                        if (RenderCustomDifficultyCard(cardRect, map, bestScore, isSelected, theme, childBlocked || !inStrip) && !childBlocked && inStrip)
                        {
                            _selectedBeatmapIndex = i;
                            _selectedDifficulty = map.Difficulty;
                            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                            activeMap = map;
                        }
                    }
                    Raylib.EndScissorMode();
                }

                // Restore outer rightViewport scissor
                Raylib.BeginScissorMode(
                    (int)MathF.Floor(rightViewport.X),
                    (int)MathF.Floor(rightViewport.Y),
                    Math.Max(1, (int)MathF.Ceiling(rightViewport.Width)),
                    Math.Max(1, (int)MathF.Ceiling(rightViewport.Height)));

                // Horizontal scroll indicator + count hint so extra difficulties are obvious
                float indY = diffY + diffH + 10f;
                string hint = $"{osuMaps.Count} dificuldades  •  role o mouse ou use ← / → para navegar";
                _fonts.DrawText(hint, new Vector2(innerX + 2f, indY - 4f), 11, theme.TextMuted);
                float trackW = Math.Clamp(innerW * 0.34f, 140f, 280f);
                float trackX = innerX + innerW - trackW;
                Raylib.DrawRectangleRounded(new Rectangle(trackX, indY, trackW, 4.5f), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.32f));
                float thumbW = Math.Clamp((innerW / totalW) * trackW, 34f, trackW);
                float thumbX = trackX + (maxScroll > 1f ? (_osuDiffScrollOffset / maxScroll) * (trackW - thumbW) : 0f);
                Raylib.DrawRectangleRounded(new Rectangle(thumbX, indY, thumbW, 4.5f), 0.5f, 4, theme.PrimaryAccent);
            }
        }
        else
        {
            float diffW = (innerW - diffGap * 2f) / 3f;
            DifficultyPreset[] diffs = [DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard];
            for (int i = 0; i < diffs.Length; i++)
            {
                DifficultyPreset diff = diffs[i];
                Rectangle cardRect = new(innerX + i * (diffW + diffGap), diffY, diffW, diffH);
                entry.Beatmaps.TryGetValue(diff, out Beatmap? diffMap);
                entry.BestScores.TryGetValue(diff, out PlayScoreRecord? bestScore);
                bool isSelected = diff == _selectedDifficulty;

                if (RenderDifficultyCard(cardRect, diff, diffMap, bestScore, isSelected, theme, childBlocked) && !childBlocked && diffMap is not null)
                {
                    _selectedDifficulty = diff;
                    _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                    activeMap = diffMap;
                }
            }
        }

        // 4. Dynamic Beatmap Stats, Mods, Offset, Speed & Focus Markers Dashboard (always full height so nothing hides in Windowed mode!)
        float dashTop = diffY + diffH + diffExtraFooterH + (layout.IsCompact ? 12f : 16f);
        float naturalDashH = MathF.Max(268f, (actionY - 16f) - dashTop);
        if (activeMap is not null)
        {
            RenderBeatmapStatsDashboard(
                new Rectangle(innerX, dashTop, innerW, naturalDashH),
                entry,
                activeMap,
                entry.Metadata,
                theme,
                childBlocked);
        }

        float totalContentBottom = (activeMap is not null ? dashTop + naturalDashH : diffY + diffH + diffExtraFooterH) + 8f;
        _lastRightContentHeight = totalContentBottom - y;

        Raylib.EndScissorMode();

        // Vertical scroll handling & sleek scrollbar for Windowed / compact resolutions
        float updatedMaxScroll = MathF.Max(0f, _lastRightContentHeight - rightViewport.Height);
        if (inRightViewport && updatedMaxScroll > 2f)
        {
            bool hoveringHorizontalStrip = orderedMaps.Count > 3 &&
                Raylib.CheckCollisionPointRec(mouse, new Rectangle(innerX, diffY, innerW, diffH));
            if (!hoveringHorizontalStrip)
            {
                float wheel = Raylib.GetMouseWheelMove();
                if (MathF.Abs(wheel) > 0.01f)
                    _rightTargetScrollOffset = Math.Clamp(_rightTargetScrollOffset - wheel * 56f, 0f, updatedMaxScroll);
            }
        }
        _rightTargetScrollOffset = Math.Clamp(_rightTargetScrollOffset, 0f, updatedMaxScroll);
        _rightScrollOffset = Math.Clamp(_rightScrollOffset, 0f, updatedMaxScroll);

        if (updatedMaxScroll > 2f)
        {
            float trackH = rightViewport.Height - 8f;
            float thumbH = Math.Clamp((rightViewport.Height / _lastRightContentHeight) * trackH, 32f, trackH);
            float thumbY = rightViewport.Y + 4f + (_rightScrollOffset / updatedMaxScroll) * (trackH - thumbH);
            float trackX = layout.RightPanel.X + layout.RightPanel.Width - 10f;
            Raylib.DrawRectangleRounded(new Rectangle(trackX, rightViewport.Y + 4f, 4f, trackH), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.30f));
            Raylib.DrawRectangleRounded(new Rectangle(trackX, thumbY, 4f, thumbH), 0.5f, 4, theme.PrimaryAccent);
        }

        // 5. Sleek Bottom Action Dock (pinned at bottom of RightPanel!)
        bool isProceduralMp3 = !entry.IsBuiltInDemo && !entry.Metadata.IsImportedOsu;
        float regenW = isProceduralMp3
            ? Math.Clamp(innerW * 0.145f, 130f, 176f)
            : Math.Clamp(innerW * 0.18f, 140f, 192f);
        float playW = Math.Clamp(innerW * 0.25f, 188f, 256f);

        Rectangle regenRect = new(innerX, actionY, regenW, btnH);
        bool canRegen = !blocked && isProceduralMp3;
        bool needsUpgrade = isProceduralMp3
            && entry.Metadata.GeneratorVersion < BeatmapGeneratorPipeline.CurrentGeneratorVersion;
        string regenLabel = entry.IsBuiltInDemo
            ? "Demo Fixo"
            : (entry.Metadata.IsImportedOsu
                ? "Mapa Oficial osu!"
                : (needsUpgrade ? $"Atualizar (v{BeatmapGeneratorPipeline.CurrentGeneratorVersion})" : "Novo Layout"));
        if (UiPrimitives.DrawButton(
                regenRect,
                regenLabel,
                _fonts,
                theme,
                isPrimary: false,
                isSelected: needsUpgrade,
                accentOverride: needsUpgrade ? theme.SecondaryAccent : null,
                audio: _audio,
                fontSize: 14,
                enabled: canRegen) && canRegen)
        {
            StartRegeneratePipeline(entry);
        }

        float nextDockX = regenRect.X + regenW + 10f;
        float dockMaxRight = innerX + innerW - playW - 144f;

        if (isProceduralMp3)
        {
            Color goldAccent = theme.IsLightMode ? new Color(180, 120, 10, 255) : new Color(250, 204, 21, 255);
            bool isFavNow = entry.IsCurrentGenerationFavorited;
            float favW = Math.Clamp(innerW * 0.13f, 122f, 152f);
            Rectangle favRect = new(nextDockX, actionY, favW, btnH);
            string favLabel = isFavNow ? "★ Favoritado" : "★ Favoritar";

            if (UiPrimitives.DrawButton(
                    favRect,
                    favLabel,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: isFavNow,
                    accentOverride: goldAccent,
                    audio: _audio,
                    fontSize: 14,
                    enabled: !blocked) && !blocked)
            {
                if (isFavNow)
                {
                    ShowToast("Esta geração já é a sua favorita!", isError: false);
                }
                else if (_store.SaveFavoriteGeneration(entry))
                {
                    ShowToast("Geração atual favoritada! Pode testar novos layouts sem medo.", isError: false);
                }
            }

            nextDockX = favRect.X + favW + 10f;

            // Show instant 1-click "Voltar Favorito" button whenever a different layout was generated!
            if (entry.HasFavoriteGeneration && !isFavNow && dockMaxRight - nextDockX >= 140f)
            {
                float restoreW = Math.Clamp(innerW * 0.145f, 138f, 174f);
                Rectangle restoreRect = new(nextDockX, actionY, restoreW, btnH);
                if (UiPrimitives.DrawButton(
                        restoreRect,
                        "← Voltar Favorito",
                        _fonts,
                        theme,
                        isPrimary: false,
                        isSelected: true,
                        accentOverride: theme.PrimaryAccent,
                        audio: _audio,
                        fontSize: 13,
                        enabled: !blocked) && !blocked)
                {
                    if (_store.RestoreFavoriteGeneration(entry))
                    {
                        IReadOnlyList<Beatmap> restoredMaps = entry.GetOrderedBeatmaps();
                        _selectedBeatmapIndex = Math.Clamp(_selectedBeatmapIndex, 0, Math.Max(0, restoredMaps.Count - 1));
                        if (restoredMaps.Count > 0)
                            _selectedDifficulty = restoredMaps[_selectedBeatmapIndex].Difficulty;
                        ShowToast("Geração favorita restaurada!", isError: false);
                    }
                    else
                    {
                        ShowToast("Não foi possível restaurar o favorito salvo.", isError: true);
                    }
                }

                nextDockX = restoreRect.X + restoreW + 10f;
            }
        }

        // Middle quick info: Active Skin clickable badge + shortcut hint (responsive!)
        float midX = nextDockX;
        float midW = MathF.Max(0f, dockMaxRight - midX);
        if (midW >= 150f)
        {
            string skinName = _skins?.ActiveDisplayName ?? "Padrão";
            float skinW = MathF.Min(midW, 218f);
            string skinText = _fonts.TruncateWithEllipsis($"Skin: {skinName}", 13, skinW - 18f, bold: true);
            Rectangle skinBtn = new(midX, actionY + 8f, skinW, 40f);
            if (UiPrimitives.DrawButton(
                    skinBtn,
                    skinText,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: _skins?.HasActiveCustomSkin == true,
                    audio: _audio,
                    fontSize: 13,
                    enabled: !blocked) && !blocked)
            {
                _openSettings();
            }

            float remainW = midW - skinBtn.Width - 12f;
            if (remainW >= 155f)
            {
                _fonts.DrawText(
                    "Enter: Jogar  •  Ctrl+O: Config",
                    new Vector2(skinBtn.X + skinBtn.Width + 14f, actionY + 20f),
                    13,
                    theme.TextMuted);
            }
        }

        // Quick Autoplay toggle right next to the Hero PLAY CTA!
        float autoW = 122f;
        Rectangle autoRect = new(innerX + innerW - playW - autoW - 10f, actionY, autoW, btnH);
        Color autoCyan = new(0x66, 0xCC, 0xFF, 255);
        if (UiPrimitives.DrawButton(
                autoRect,
                _settings.AutoplayEnabled ? "AUTO: ON" : "AUTO: OFF",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: _settings.AutoplayEnabled,
                accentOverride: autoCyan,
                audio: _audio,
                fontSize: 13,
                enabled: !blocked) && !blocked)
        {
            _settings.AutoplayEnabled = !_settings.AutoplayEnabled;
            try { _store.SaveSettings(_settings); } catch { }
            ShowToast(
                _settings.AutoplayEnabled ? "Autoplay ativado! O bot jogará o mapa automaticamente." : "Autoplay desativado.",
                isError: false);
        }

        // Large glowing osu!lazer slanted Hero PLAY CTA button with smooth OutQuint hover expansion!
        Rectangle playRect = new(innerX + innerW - playW, actionY, playW, btnH);
        bool playHovered = !blocked && activeMap is not null && UiPrimitives.CheckPointInParallelogram(Raylib.GetMousePosition(), playRect, 14f);
        _playHover01 = UiMotion.Damp(_playHover01, playHovered ? 1f : 0f, 0.055f, Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f));
        float playEase = UiMotion.OutQuint(_playHover01);

        Color playAccent = _settings.AutoplayEnabled ? autoCyan : theme.PrimaryAccent;
        if (!theme.IsLightMode && activeMap is not null)
        {
            float pulse = 2.0f + _lastMusicEnergy * 5.0f + playEase * 3.5f;
            UiPrimitives.DrawParallelogram(
                new Rectangle(playRect.X - pulse, playRect.Y - pulse * 0.6f, playRect.Width + pulse * 2f, playRect.Height + pulse * 1.2f),
                14f,
                UiTheme.WithAlpha(playAccent, 0.18f + _lastMusicEnergy * 0.24f + playEase * 0.12f));
        }

        string playLabel = _pendingLaunchOnDecode
            ? "CARREGANDO..."
            : (_settings.AutoplayEnabled ? "   AUTOPLAY" : "   JOGAR");
        if (UiPrimitives.DrawSlantedButton(
                playRect,
                playLabel,
                null,
                _fonts,
                theme,
                skewPx: 14f,
                hoverExpand01: playEase,
                isPrimary: true,
                isSelected: false,
                accentOverride: playAccent,
                audio: _audio,
                fontSize: _settings.AutoplayEnabled ? 19 : 21,
                enabled: !blocked && activeMap is not null,
                interactable: !blocked && activeMap is not null) && !blocked && activeMap is not null)
        {
            LaunchSelectedGameplay();
        }

        if (!_pendingLaunchOnDecode)
        {
            Color iconCol = theme.Id == VisualThemeId.MonochromeDark
                ? new Color(10, 11, 15, 255)
                : Color.White;
            DrawPlayTriangle(new Vector2(playRect.X + playRect.Width * 0.5f - 44f, playRect.Y + btnH * 0.5f), 8.2f, iconCol);
        }
    }

    private void RenderPersonalBestShowcase(
        Rectangle rect,
        LibrarySongEntry entry,
        PlayScoreRecord? best,
        Beatmap? map,
        UiTheme theme,
        bool blocked)
    {
        float round = UiPrimitives.ComputeRoundness(rect, 12f);
        Color bg = theme.IsLightMode
            ? new Color(255, 255, 255, 190)
            : new Color(12, 18, 34, 195);
        Color accent = map is not null ? ScreenUiHelper.GetDifficultyColor(map.Difficulty, theme) : theme.PrimaryAccent;

        Raylib.DrawRectangleRounded(rect, round, 8, bg);
        Raylib.DrawRectangleRoundedLinesEx(rect, round, 8, 1.1f, UiTheme.WithAlpha(best is not null ? accent : theme.PanelBorder, 0.60f));

        IReadOnlyList<PlayScoreRecord> history = map is not null ? entry.GetScoreHistory(map) : Array.Empty<PlayScoreRecord>();
        string headerText = history.Count > 1 ? $"SEU RECORDE (TOP {history.Count})" : "SEU RECORDE";
        _fonts.DrawText(headerText, new Vector2(rect.X + 14f, rect.Y + 11f), 11, theme.TextMuted, bold: true);

        bool hasReplay = map is not null && !string.IsNullOrWhiteSpace(map.Id) && _store.HasReplay(entry, map.Id);
        if (hasReplay)
        {
            Rectangle repBtn = new(rect.X + rect.Width - 78f, rect.Y + 7f, 68f, 22f);
            if (UiPrimitives.DrawButton(
                    repBtn,
                    "▶ Replay",
                    _fonts,
                    theme,
                    isSelected: true,
                    accentOverride: new Color(0xFF, 0xCC, 0x22, 255),
                    audio: _audio,
                    fontSize: 11,
                    enabled: !blocked) && !blocked)
            {
                ReplayData? replay = _store.LoadReplay(entry, map!.Id);
                if (replay is not null && replay.Frames.Count > 0)
                    LaunchSelectedGameplay(replay);
                else
                    ShowToast("Replay indisponível para esta dificuldade.", isError: true);
            }
        }

        if (best is not null)
        {
            string gradeStr = best.Grade.ToString();
            Color gradeCol = best.Grade switch
            {
                Grade.SS => new Color(250, 204, 21, 255),
                Grade.S => theme.PrimaryAccent,
                Grade.A => theme.EasyColor,
                Grade.B => theme.NormalColor,
                _ => theme.HardColor
            };

            Vector2 gCenter = new(rect.X + 38f, rect.Y + rect.Height * 0.5f + 10f);
            if (!theme.IsLightMode)
                Raylib.DrawCircleV(gCenter, 24f, UiTheme.WithAlpha(gradeCol, 0.18f));
            _fonts.DrawTextCentered(gradeStr, gCenter, 32, gradeCol, bold: true);

            float infoX = rect.X + 74f;
            _fonts.DrawText(ScreenUiHelper.FormatScore8(best.Score), new Vector2(infoX, rect.Y + 34f), 17, theme.TextPrimary, bold: true);
            string ppPart = best.Pp > 0.05 ? $"  ·  {best.Pp:F0} pp" : string.Empty;
            _fonts.DrawText($"{best.Accuracy:F2}%{ppPart}", new Vector2(infoX, rect.Y + 57f), 14, theme.PrimaryAccent, bold: true);
            string modPart = string.IsNullOrWhiteSpace(best.ModsLabel) ? string.Empty : $" · {best.ModsLabel}";
            _fonts.DrawText($"Combo: {best.MaxCombo}x{modPart}", new Vector2(infoX, rect.Y + 79f), 12, theme.TextMuted);

            if (history.Count > 1 && rect.Height >= 118f)
            {
                PlayScoreRecord second = history[1];
                string runnerUp = _fonts.TruncateWithEllipsis(
                    $"#2 {second.Grade} · {second.Score:N0} · {second.Accuracy:F1}%",
                    11,
                    rect.Width - (infoX - rect.X) - 10f);
                _fonts.DrawText(runnerUp, new Vector2(infoX, rect.Y + 99f), 11, UiTheme.WithAlpha(theme.TextMuted, 0.85f));
            }
        }
        else
        {
            _fonts.DrawTextCentered(
                "SEM RECORDE",
                new Vector2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f + 2f),
                15,
                theme.TextPrimary,
                bold: true);
            _fonts.DrawTextCentered(
                "Jogue esta dificuldade",
                new Vector2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f + 26f),
                12,
                theme.TextMuted);
        }
    }

    private void RenderBeatmapStatsDashboard(
        Rectangle rect,
        LibrarySongEntry entry,
        Beatmap map,
        BeatmapSetMetadata metadata,
        UiTheme theme,
        bool blocked)
    {
        float gap = 12f;
        bool hasSecondRow = rect.Height >= 178f;
        float topRowH = hasSecondRow ? MathF.Min(92f, rect.Height * 0.44f) : rect.Height;

        // Top sub-row: 4 Animated Stat Bar Cards (AR, CS, OD, HP)
        float cardW = (rect.Width - gap * 3f) / 4f;
        bool arModded = _settings.ApproachRateOverride > 0.05f;
        Color arAccent = arModded ? new Color(0xFF, 0xCC, 0x22, 255) : theme.PrimaryAccent;
        DrawAnimatedStatBarCard(new Rectangle(rect.X, rect.Y, cardW, topRowH), arModded ? "AR (MOD)" : "AR", arModded ? "Manual" : "Velocidade", _animAr, 10f, arAccent, theme);
        DrawAnimatedStatBarCard(new Rectangle(rect.X + (cardW + gap), rect.Y, cardW, topRowH), "CS", "Tamanho", _animCs, 10f, theme.SecondaryAccent, theme);
        DrawAnimatedStatBarCard(new Rectangle(rect.X + 2f * (cardW + gap), rect.Y, cardW, topRowH), "OD", "Precisão", _animOd, 10f, theme.EasyColor, theme);
        DrawAnimatedStatBarCard(new Rectangle(rect.X + 3f * (cardW + gap), rect.Y, cardW, topRowH), "HP", "Vida", _animHp, 10f, theme.HardColor, theme);

        if (!hasSecondRow)
            return;

        // Bottom sub-row: Object Composition Card + Quick Controls & Active Setup Card
        float row2Y = rect.Y + topRowH + gap;
        float row2H = MathF.Max(82f, rect.Height - topRowH - gap);
        float halfW = (rect.Width - gap) * 0.5f;

        // Left card: Beatmap Object Composition (Circles / Sliders / Spinners / Summary)
        Rectangle compRect = new(rect.X, row2Y, halfW, row2H);
        float compRound = UiPrimitives.ComputeRoundness(compRect, 14f);
        Color cardFill = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, theme.BackgroundBase, 0.25f)
            : new Color(8, 13, 24, 155);
        Raylib.DrawRectangleRounded(compRect, compRound, 8, cardFill);
        Raylib.DrawRectangleRoundedLinesEx(compRect, compRound, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.45f));

        int circles = 0, sliders = 0, spinners = 0;
        for (int i = 0; i < map.Objects.Count; i++)
        {
            if (map.Objects[i] is HitCircle) circles++;
            else if (map.Objects[i] is Slider) sliders++;
            else if (map.Objects[i] is Spinner) spinners++;
        }
        int totalObjs = Math.Max(1, map.Objects.Count);
        float speed = _settings.PlaybackSpeed;
        double durSec = Math.Max(1.0, (metadata.DurationMs / speed) / 1000.0);
        double nps = map.Objects.Count / durSec;

        _fonts.DrawText("COMPOSIÇÃO DO MAPA", new Vector2(compRect.X + 16f, compRect.Y + 12f), 11, theme.TextMuted, bold: true);
        _fonts.DrawTextRight($"{nps:F1} notas/s", new Vector2(compRect.X + compRect.Width - 16f, compRect.Y + 12f), 12, theme.PrimaryAccent, bold: true);

        // Segmented proportion bar
        float segX = compRect.X + 16f;
        float segW = compRect.Width - 32f;
        float segY = compRect.Y + 34f;
        float segH = 9f;
        float cW = segW * ((float)circles / totalObjs);
        float sW = segW * ((float)sliders / totalObjs);
        float pW = MathF.Max(0f, segW - cW - sW);

        Raylib.DrawRectangleRounded(new Rectangle(segX, segY, segW, segH), 0.5f, 6, UiTheme.WithAlpha(theme.PanelBorder, 0.28f));
        if (cW > 2f) Raylib.DrawRectangleRounded(new Rectangle(segX, segY, cW, segH), 0.5f, 6, theme.PrimaryAccent);
        if (sW > 2f) Raylib.DrawRectangleRounded(new Rectangle(segX + cW, segY, sW, segH), 0.5f, 6, theme.SecondaryAccent);
        if (pW > 2f) Raylib.DrawRectangleRounded(new Rectangle(segX + cW + sW, segY, pW, segH), 0.5f, 6, theme.EasyColor);

        // Row 1 metrics
        float legY = segY + 18f;
        float colW = segW / 3f;
        DrawMiniLegend(segX, legY, "Círculos", circles.ToString(), theme.PrimaryAccent, theme);
        DrawMiniLegend(segX + colW, legY, "Sliders", sliders.ToString(), theme.SecondaryAccent, theme);
        DrawMiniLegend(segX + colW * 2f, legY, "Spinners", spinners.ToString(), theme.EasyColor, theme);

        // Row 2: 3 Generation Focus Markers (Automático / Voz / Batida) directly inside the left card!
        if (row2H >= 134f)
        {
            float divY = legY + 46f;
            Raylib.DrawLineEx(
                new Vector2(segX, divY),
                new Vector2(segX + segW, divY),
                1f,
                UiTheme.WithAlpha(theme.PanelBorder, 0.24f));

            bool isProcedural = !entry.IsBuiltInDemo && !entry.Metadata.IsImportedOsu;
            BeatmapFocusMode activeFocus = isProcedural ? entry.Metadata.FocusMode : _selectedFocusMode;

            float focusLabelY = divY + 8f;
            _fonts.DrawText("MARCADOR DE GERAÇÃO", new Vector2(segX, focusLabelY), 11, theme.TextMuted, bold: true);
            string focusHint = isProcedural ? $"Ativo: {FormatFocusLabel(activeFocus)}" : $"Padrão MP3: {FormatFocusLabel(activeFocus)}";
            _fonts.DrawTextRight(focusHint, new Vector2(segX + segW, focusLabelY - 1f), 11, theme.PrimaryAccent, bold: true);

            float fBtnY = focusLabelY + 19f;
            float fBtnH = MathF.Min(32f, compRect.Y + compRect.Height - fBtnY - 10f);
            if (fBtnH >= 24f)
            {
                const float fGap = 6f;
                float fBtnW = (segW - fGap * 3f) / 4f;
                (BeatmapFocusMode Mode, string Label, Color Accent)[] markers =
                [
                    (BeatmapFocusMode.Auto, "Automático", theme.PrimaryAccent),
                    (BeatmapFocusMode.Vocals, "Voz", theme.SecondaryAccent),
                    (BeatmapFocusMode.Melody, "Melodia", new Color(192, 132, 252, 255)),
                    (BeatmapFocusMode.Beat, "Batida", new Color(0xFF, 0xCC, 0x22, 255))
                ];

                for (int m = 0; m < markers.Length; m++)
                {
                    var mk = markers[m];
                    bool isSel = activeFocus == mk.Mode;
                    Rectangle mRect = new(segX + m * (fBtnW + fGap), fBtnY, fBtnW, fBtnH);
                    if (UiPrimitives.DrawButton(
                            mRect,
                            mk.Label,
                            _fonts,
                            theme,
                            isSelected: isSel,
                            accentOverride: mk.Accent,
                            audio: _audio,
                            fontSize: 12,
                            enabled: !blocked) && !blocked)
                    {
                        _selectedFocusMode = mk.Mode;
                        if (isProcedural)
                        {
                            StartRegeneratePipeline(entry, mk.Mode);
                        }
                        else
                        {
                            ShowToast($"Marcador padrão para próximos MP3: {mk.Label}", isError: false);
                        }
                    }
                }
            }
        }

        // Right card: Classic Mods + Local Offset + Speed Multiplier
        Rectangle infoRect = new(rect.X + halfW + gap, row2Y, halfW, row2H);
        Raylib.DrawRectangleRounded(infoRect, compRound, 8, cardFill);
        Raylib.DrawRectangleRoundedLinesEx(infoRect, compRound, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.45f));

        _fonts.DrawText("MODS & OFFSET LOCAL", new Vector2(infoRect.X + 16f, infoRect.Y + 12f), 11, theme.TextMuted, bold: true);

        // Local per-song Audio Offset stepper (-150ms .. +150ms, step 5ms)
        double localOff = Math.Round(entry.Metadata.LocalAudioOffsetMs);
        string localOffStr = localOff > 0 ? $"+{localOff:F0}ms" : $"{localOff:F0}ms";
        float offBtnW = 24f;
        float offBtnH = 20f;
        float offRightX = infoRect.X + infoRect.Width - 16f;
        float offY = infoRect.Y + 8f;
        Rectangle offPlusRect = new(offRightX - offBtnW, offY, offBtnW, offBtnH);
        Rectangle offMinusRect = new(offPlusRect.X - 66f - offBtnW, offY, offBtnW, offBtnH);

        if (UiPrimitives.DrawButton(offMinusRect, "-", _fonts, theme, fontSize: 12, enabled: !blocked && localOff > -150.0, audio: _audio) && !blocked)
        {
            entry.Metadata.LocalAudioOffsetMs = Math.Clamp(localOff - 5.0, -150.0, 150.0);
            try { _store.SaveSongMetadata(entry); } catch { }
        }

        _fonts.DrawTextCentered(
            localOffStr,
            new Vector2((offMinusRect.X + offBtnW + offPlusRect.X) * 0.5f, offY + offBtnH * 0.5f),
            11,
            Math.Abs(localOff) > 0.5 ? theme.SecondaryAccent : theme.TextMuted,
            bold: true);

        if (UiPrimitives.DrawButton(offPlusRect, "+", _fonts, theme, fontSize: 12, enabled: !blocked && localOff < 150.0, audio: _audio) && !blocked)
        {
            entry.Metadata.LocalAudioOffsetMs = Math.Clamp(localOff + 5.0, -150.0, 150.0);
            try { _store.SaveSongMetadata(entry); } catch { }
        }

        // Classic osu!standard Mods toggle row (HD, HR, EZ, FL, RX, AP)
        float iy = infoRect.Y + 34f;
        float modRowX = infoRect.X + 16f;
        float modRowW = infoRect.Width - 32f;
        const float modGap = 6f;
        (GameplayMods Mod, string Code, Color Accent)[] modItems =
        [
            (GameplayMods.Hidden, "HD", new Color(0xFF, 0xCC, 0x22, 255)),
            (GameplayMods.HardRock, "HR", new Color(244, 63, 94, 255)),
            (GameplayMods.Easy, "EZ", theme.EasyColor),
            (GameplayMods.Flashlight, "FL", new Color(192, 132, 252, 255)),
            (GameplayMods.Relax, "RX", theme.SecondaryAccent),
            (GameplayMods.Autopilot, "AP", theme.PrimaryAccent)
        ];
        float modBtnW = (modRowW - modGap * (modItems.Length - 1)) / modItems.Length;
        float modBtnH = 34f;
        for (int mi = 0; mi < modItems.Length; mi++)
        {
            var m = modItems[mi];
            bool active = (_settings.ActiveMods & m.Mod) != 0;
            Rectangle mBtn = new(modRowX + mi * (modBtnW + modGap), iy, modBtnW, modBtnH);
            if (UiPrimitives.DrawButton(
                    mBtn,
                    m.Code,
                    _fonts,
                    theme,
                    isSelected: active,
                    accentOverride: m.Accent,
                    audio: _audio,
                    fontSize: 13,
                    enabled: !blocked) && !blocked)
            {
                _settings.ActiveMods = ModHelper.Toggle(_settings.ActiveMods, m.Mod);
                try { _store.SaveSettings(_settings); } catch { }
            }
        }

        if (row2H >= 134f)
        {
            float divY = iy + 44f;
            Raylib.DrawLineEx(
                new Vector2(infoRect.X + 16f, divY),
                new Vector2(infoRect.X + infoRect.Width - 16f, divY),
                1f,
                UiTheme.WithAlpha(theme.PanelBorder, 0.24f));

            // Interactive Speed Multiplier (0.50x to 4.00x) right in Song Select!
            float speedLabelY = divY + 8f;
            _fonts.DrawText("VELOCIDADE DA MÚSICA (ATÉ 4x)", new Vector2(infoRect.X + 16f, speedLabelY), 11, theme.TextMuted, bold: true);
            string speedStatus = speed > 1.01f
                ? $"{speed:F2}x  (+{(int)MathF.Round((speed - 1f) * 25f)}% score)"
                : (speed < 0.99f ? $"{speed:F2}x  (Lento)" : "1.00x  (Normal)");
            Color speedTagCol = speed > 1.01f
                ? new Color(251, 146, 60, 255)
                : theme.PrimaryAccent;
            _fonts.DrawTextRight(speedStatus, new Vector2(infoRect.X + infoRect.Width - 16f, speedLabelY - 1f), 12, speedTagCol, bold: true);

            float btnY = speedLabelY + 19f;
            float btnH = MathF.Min(32f, infoRect.Y + infoRect.Height - btnY - 10f);
            if (btnH >= 24f)
            {
                float rowX = infoRect.X + 16f;
                float rowW = infoRect.Width - 32f;
                const float gapBtn = 6f;
                float stepBtnW = 34f;
                float[] presets = [1.0f, 1.5f, 2.0f, 3.0f, 4.0f];
                float presetW = (rowW - stepBtnW * 2f - gapBtn * (presets.Length + 1)) / presets.Length;

                bool speedChanged = false;
                if (UiPrimitives.DrawButton(
                        new Rectangle(rowX, btnY, stepBtnW, btnH),
                        "-",
                        _fonts,
                        theme,
                        fontSize: 15,
                        enabled: !blocked && speed > 0.51f,
                        audio: _audio) && !blocked)
                {
                    _settings.PlaybackSpeed = MathF.Round(Math.Max(0.50f, speed - 0.25f) * 20f) / 20f;
                    speedChanged = true;
                }

                float cx = rowX + stepBtnW + gapBtn;
                for (int p = 0; p < presets.Length; p++)
                {
                    float pv = presets[p];
                    bool activePreset = MathF.Abs(speed - pv) < 0.02f;
                    string label = pv == MathF.Floor(pv) ? $"{(int)pv}x" : $"{pv:F1}x";
                    Color pAccent = pv >= 3.0f
                        ? new Color(244, 63, 94, 255)
                        : (pv > 1.0f ? new Color(251, 146, 60, 255) : theme.PrimaryAccent);

                    if (UiPrimitives.DrawButton(
                            new Rectangle(cx, btnY, presetW, btnH),
                            label,
                            _fonts,
                            theme,
                            isSelected: activePreset,
                            accentOverride: pAccent,
                            fontSize: 13,
                            enabled: !blocked,
                            audio: _audio) && !blocked)
                    {
                        _settings.PlaybackSpeed = pv;
                        speedChanged = true;
                    }
                    cx += presetW + gapBtn;
                }

                if (UiPrimitives.DrawButton(
                        new Rectangle(cx, btnY, stepBtnW, btnH),
                        "+",
                        _fonts,
                        theme,
                        fontSize: 15,
                        enabled: !blocked && speed < 3.99f,
                        audio: _audio) && !blocked)
                {
                    _settings.PlaybackSpeed = MathF.Round(Math.Min(4.00f, speed + 0.25f) * 20f) / 20f;
                    speedChanged = true;
                }

                if (speedChanged)
                {
                    _audio.ApplySettings(_settings);
                    try { _store.SaveSettings(_settings); } catch { }
                }
            }
        }
        else if (row2H >= 102f)
        {
            _fonts.DrawText(
                _fonts.TruncateWithEllipsis("Arraste .mp3, .osz ou .osk direto na janela ou clique em '+ Importar Arquivos'.", 12, infoRect.Width - 32f),
                new Vector2(infoRect.X + 16f, infoRect.Y + row2H - 22f),
                12,
                theme.TextMuted);
        }

        _ = blocked;
    }

    private void DrawAnimatedStatBarCard(
        Rectangle rect,
        string code,
        string subtitle,
        float value,
        float maxValue,
        Color accent,
        UiTheme theme)
    {
        float round = UiPrimitives.ComputeRoundness(rect, 13f);
        Color fill = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, theme.BackgroundBase, 0.25f)
            : new Color(8, 13, 24, 155);
        Raylib.DrawRectangleRounded(rect, round, 8, fill);
        Raylib.DrawRectangleRoundedLinesEx(rect, round, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.45f));

        _fonts.DrawText(code, new Vector2(rect.X + 14f, rect.Y + 12f), 14, accent, bold: true);
        _fonts.DrawText(subtitle, new Vector2(rect.X + 14f, rect.Y + 31f), 11, theme.TextMuted);
        _fonts.DrawTextRight($"{value:F1}", new Vector2(rect.X + rect.Width - 14f, rect.Y + 14f), 22, theme.TextPrimary, bold: true);

        // Smooth glowing progress bar
        float barX = rect.X + 14f;
        float barW = MathF.Max(20f, rect.Width - 28f);
        float barY = rect.Y + rect.Height - 18f;
        float barH = 7f;
        float frac = Math.Clamp(value / MathF.Max(1f, maxValue), 0.04f, 1f);

        Raylib.DrawRectangleRounded(new Rectangle(barX, barY, barW, barH), 0.5f, 6, UiTheme.WithAlpha(theme.PanelBorder, 0.30f));
        Raylib.DrawRectangleRounded(new Rectangle(barX, barY, barW * frac, barH), 0.5f, 6, accent);
    }

    private void DrawMiniLegend(float x, float y, string label, string value, Color dotColor, UiTheme theme)
    {
        Raylib.DrawCircleV(new Vector2(x + 5f, y + 9f), 4f, dotColor);
        _fonts.DrawText(label, new Vector2(x + 15f, y + 1f), 12, theme.TextMuted);
        _fonts.DrawText(value, new Vector2(x + 15f, y + 19f), 17, theme.TextPrimary, bold: true);
    }

    private void RenderBackdropSpectrumBars(int screenW, int screenH, UiTheme theme)
    {
        int bars = _spectrumBars.Length;
        if (bars <= 0)
            return;

        float totalW = screenW;
        float step = totalW / bars;
        float barW = MathF.Max(4f, step - 6f);
        float maxBarH = Math.Clamp(screenH * 0.22f, 90f, 230f);

        for (int i = 0; i < bars; i++)
        {
            float v = Math.Clamp(_spectrumBars[i], 0f, 1f);
            float h = 8f + v * maxBarH;
            float t = (float)i / Math.Max(1, bars - 1);
            Color col = UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, t);
            float alpha = theme.IsLightMode ? (0.10f + v * 0.16f) : (0.12f + v * 0.26f);

            int bx = (int)MathF.Round(i * step + 3f);
            int by = (int)MathF.Round(screenH - h);
            Raylib.DrawRectangleGradientV(
                bx,
                by,
                Math.Max(2, (int)MathF.Round(barW)),
                Math.Max(2, (int)MathF.Round(h)),
                UiTheme.WithAlpha(col, alpha),
                UiTheme.WithAlpha(col, 0f));
        }
    }

    private bool RenderDifficultyCard(
        Rectangle rect,
        DifficultyPreset diff,
        Beatmap? map,
        PlayScoreRecord? bestScore,
        bool isSelected,
        UiTheme theme,
        bool blocked)
    {
        Vector2 mouse = Raylib.GetMousePosition();
        bool available = map is not null;
        bool hovered = !blocked && available && Raylib.CheckCollisionPointRec(mouse, rect);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color diffColor = ScreenUiHelper.GetDifficultyColor(diff, theme);
        UiPrimitives.DrawGlassPanel(
            rect,
            theme,
            radius: 12f,
            highlighted: isSelected || hovered,
            accentOverride: diffColor,
            alpha: available ? 1f : 0.45f);

        // Top color bar
        Raylib.DrawRectangleRounded(
            new Rectangle(rect.X + 12f, rect.Y + 8f, rect.Width - 24f, 4f),
            0.5f,
            4,
            diffColor);

        string diffName = ScreenUiHelper.GetDifficultyDisplayName(diff);
        _fonts.DrawText(diffName, new Vector2(rect.X + 14f, rect.Y + 20f), 16, theme.TextPrimary, bold: true);

        if (map is not null)
        {
            _fonts.DrawTextRight(
                $"★ {map.StarRating:F2}",
                new Vector2(rect.X + rect.Width - 14f, rect.Y + 20f),
                14,
                diffColor,
                bold: true);

            // Compact mid spec strip (eliminates empty void inside difficulty cards!)
            string specStrip = _fonts.TruncateWithEllipsis(
                $"AR {map.Ar:F1}  ·  CS {map.Cs:F1}  ·  OD {map.Od:F1}  ·  {map.Objects.Count} notas",
                12,
                rect.Width - 28f);
            _fonts.DrawText(specStrip, new Vector2(rect.X + 14f, rect.Y + 46f), 12, theme.TextMuted);

            float meterY = rect.Y + 66f;
            float meterW = rect.Width - 28f;
            float srFrac = (float)Math.Clamp(map.StarRating / 7.5, 0.08, 1.0);
            Raylib.DrawRectangleRounded(new Rectangle(rect.X + 14f, meterY, meterW, 4f), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.25f));
            Raylib.DrawRectangleRounded(new Rectangle(rect.X + 14f, meterY, meterW * srFrac, 4f), 0.5f, 4, UiTheme.WithAlpha(diffColor, 0.85f));

            if (bestScore is not null)
            {
                string gradeStr = bestScore.Grade.ToString();
                Rectangle gradeBadge = new(rect.X + 14f, rect.Y + rect.Height - 44f, 34f, 30f);
                Raylib.DrawRectangleRounded(gradeBadge, 0.35f, 6, UiTheme.WithAlpha(diffColor, theme.IsLightMode ? 0.16f : 0.24f));
                Raylib.DrawRectangleRoundedLinesEx(gradeBadge, 0.35f, 6, 1.0f, UiTheme.WithAlpha(diffColor, 0.75f));
                _fonts.DrawTextCentered(
                    gradeStr,
                    new Vector2(gradeBadge.X + gradeBadge.Width * 0.5f, gradeBadge.Y + gradeBadge.Height * 0.5f),
                    15,
                    theme.IsLightMode ? theme.TextPrimary : diffColor,
                    bold: true);

                float scoreX = gradeBadge.X + gradeBadge.Width + 10f;
                _fonts.DrawText(
                    ScreenUiHelper.FormatScore8(bestScore.Score),
                    new Vector2(scoreX, rect.Y + rect.Height - 44f),
                    14,
                    theme.TextPrimary,
                    bold: true);
                _fonts.DrawText(
                    $"{bestScore.Accuracy:F2}% · {bestScore.MaxCombo}x",
                    new Vector2(scoreX, rect.Y + rect.Height - 25f),
                    12,
                    theme.TextMuted);
            }
            else
            {
                _fonts.DrawText(
                    "Sem recorde local ainda",
                    new Vector2(rect.X + 14f, rect.Y + rect.Height - 28f),
                    12,
                    UiTheme.WithAlpha(theme.TextMuted, 0.78f));
            }
        }
        else
        {
            _fonts.DrawText("Indisponível", new Vector2(rect.X + 14f, rect.Y + rect.Height - 34f), 13, theme.TextMuted);
        }

        return clicked;
    }

    private bool RenderCustomDifficultyCard(
        Rectangle rect,
        Beatmap map,
        PlayScoreRecord? bestScore,
        bool isSelected,
        UiTheme theme,
        bool blocked)
    {
        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = !blocked && Raylib.CheckCollisionPointRec(mouse, rect);
        bool clicked = hovered && Raylib.IsMouseButtonPressed(MouseButton.Left);

        Color diffColor = GetStarTierColor(map.StarRating, theme);

        UiPrimitives.DrawGlassPanel(
            rect,
            theme,
            radius: 12f,
            highlighted: isSelected || hovered,
            accentOverride: diffColor);

        Raylib.DrawRectangleRounded(
            new Rectangle(rect.X + 12f, rect.Y + 8f, rect.Width - 24f, 4f),
            0.5f,
            4,
            diffColor);

        string srText = $"★ {map.StarRating:F2}";
        float srW = _fonts.MeasureText(srText, 14, bold: true).X;
        string name = _fonts.TruncateWithEllipsis(map.DisplayDifficultyName, 15, MathF.Max(40f, rect.Width - srW - 34f), bold: true);
        _fonts.DrawText(name, new Vector2(rect.X + 14f, rect.Y + 20f), 15, theme.TextPrimary, bold: true);
        _fonts.DrawTextRight(srText, new Vector2(rect.X + rect.Width - 14f, rect.Y + 20f), 14, diffColor, bold: true);

        // Compact mid spec strip + star-difficulty meter
        string specStrip = _fonts.TruncateWithEllipsis(
            $"AR {map.Ar:F1}  ·  CS {map.Cs:F1}  ·  OD {map.Od:F1}  ·  {map.Objects.Count} notas",
            12,
            rect.Width - 28f);
        _fonts.DrawText(specStrip, new Vector2(rect.X + 14f, rect.Y + 46f), 12, theme.TextMuted);

        float meterY = rect.Y + 66f;
        float meterW = rect.Width - 28f;
        float srFrac = (float)Math.Clamp(map.StarRating / 7.5, 0.08, 1.0);
        Raylib.DrawRectangleRounded(new Rectangle(rect.X + 14f, meterY, meterW, 4f), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.25f));
        Raylib.DrawRectangleRounded(new Rectangle(rect.X + 14f, meterY, meterW * srFrac, 4f), 0.5f, 4, UiTheme.WithAlpha(diffColor, 0.85f));

        if (bestScore is not null)
        {
            string gradeStr = bestScore.Grade.ToString();
            Rectangle gradeBadge = new(rect.X + 14f, rect.Y + rect.Height - 44f, 34f, 30f);
            Raylib.DrawRectangleRounded(gradeBadge, 0.35f, 6, UiTheme.WithAlpha(diffColor, theme.IsLightMode ? 0.16f : 0.24f));
            Raylib.DrawRectangleRoundedLinesEx(gradeBadge, 0.35f, 6, 1.0f, UiTheme.WithAlpha(diffColor, 0.75f));
            _fonts.DrawTextCentered(
                gradeStr,
                new Vector2(gradeBadge.X + gradeBadge.Width * 0.5f, gradeBadge.Y + gradeBadge.Height * 0.5f),
                15,
                theme.IsLightMode ? theme.TextPrimary : diffColor,
                bold: true);
            _fonts.DrawText($"{bestScore.Score:N0}", new Vector2(gradeBadge.X + 42f, gradeBadge.Y + 1f), 13, theme.TextPrimary, bold: true);
            _fonts.DrawText($"{bestScore.Accuracy:F2}%  ·  {bestScore.MaxCombo}x", new Vector2(gradeBadge.X + 42f, gradeBadge.Y + 17f), 12, theme.TextMuted);
        }
        else
        {
            string sub = string.IsNullOrWhiteSpace(map.Creator) ? "osu!standard" : $"Mapeado por {map.Creator}";
            _fonts.DrawText(_fonts.TruncateWithEllipsis(sub, 12, rect.Width - 28f), new Vector2(rect.X + 14f, rect.Y + rect.Height - 28f), 12, UiTheme.WithAlpha(theme.TextMuted, 0.85f));
        }

        return clicked;
    }

    private float DrawInfoPill(float x, float y, string text, Color accent, UiTheme theme)
    {
        Vector2 size = _fonts.MeasureText(text, 13, bold: true);
        float w = size.X + 22f;
        float h = 28f;
        Rectangle r = new(x, y, w, h);
        Raylib.DrawRectangleRounded(r, 0.48f, 8, UiTheme.WithAlpha(accent, theme.IsLightMode ? 0.16f : 0.24f));
        Raylib.DrawRectangleRoundedLinesEx(r, 0.48f, 8, 1.15f, UiTheme.WithAlpha(accent, 0.78f));
        _fonts.DrawTextCentered(
            text,
            new Vector2(r.X + w * 0.5f, r.Y + h * 0.5f),
            13,
            theme.IsLightMode ? theme.TextPrimary : Color.White,
            bold: true);
        return w;
    }

    private void RenderAnalyzingModal(int screenW, int screenH, UiTheme theme)
    {
        string stage;
        float progress;
        JobKind kind;
        lock (_jobLock)
        {
            if (_activeJob is null)
                return;
            stage = _activeJob.StageName;
            progress = Math.Clamp(_activeJob.Progress01, 0f, 1f);
            kind = _activeJob.Kind;
        }

        Color backdrop = theme.IsLightMode
            ? new Color(235, 240, 248, 180)
            : new Color(4, 7, 14, 195);
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        float cardW = Math.Clamp(screenW * 0.40f, 380f, 500f);
        float cardH = 196f;
        Rectangle card = new((screenW - cardW) * 0.5f, (screenH - cardH) * 0.5f, cardW, cardH);

        UiPrimitives.DrawGlassPanel(card, theme, radius: 18f, highlighted: true);

        string title = kind switch
        {
            JobKind.Import => "Importando & Analisando MP3",
            JobKind.ImportOsz => "Importando Mapa osu!",
            _ => "Regerando Mapas"
        };
        _fonts.DrawTextCentered(title, new Vector2(card.X + cardW * 0.5f, card.Y + 40f), 22, theme.TextPrimary, bold: true);

        string safeStage = _fonts.TruncateWithEllipsis(stage, 15, cardW - 60f);
        _fonts.DrawTextCentered(safeStage, new Vector2(card.X + cardW * 0.5f, card.Y + 78f), 15, theme.PrimaryAccent, bold: true);

        // Progress bar
        float barW = cardW - 72f;
        float barH = 14f;
        float barX = card.X + 36f;
        float barY = card.Y + 114f;
        Rectangle barTrack = new(barX, barY, barW, barH);
        Raylib.DrawRectangleRounded(barTrack, 0.5f, 8, UiTheme.WithAlpha(theme.PanelBorder, 0.45f));

        float fillW = MathF.Max(barH, barW * progress);
        if (progress > 0.005f)
        {
            Color fillCol = UiTheme.LerpColor(theme.PrimaryAccent, theme.SecondaryAccent, progress);
            Raylib.DrawRectangleRounded(new Rectangle(barX, barY, fillW, barH), 0.5f, 8, fillCol);
            if (theme.IsGlossyAero)
            {
                Raylib.DrawRectangleRounded(
                    new Rectangle(barX + 2f, barY + 2f, MathF.Max(4f, fillW - 4f), barH * 0.44f),
                    0.5f,
                    6,
                    new Color(255, 255, 255, 64));
            }
        }

        int pct = (int)MathF.Round(progress * 100f);
        _fonts.DrawTextCentered($"{pct}%", new Vector2(card.X + cardW * 0.5f, card.Y + 152f), 15, theme.TextMuted, bold: true);
    }

    private void DrawCoverThumbnail(Rectangle rect, LibrarySongEntry entry, UiTheme theme, bool spinWhenPlaying)
    {
        Texture2D? tex = GetOrLoadThumbnail(entry);
        float round = UiPrimitives.ComputeRoundness(rect, 10f);

        if (tex is { } validTex && validTex.Id != 0 && Raylib.IsTextureValid(validTex))
        {
            // Center-crop square from cover texture
            float size = MathF.Min(validTex.Width, validTex.Height);
            Rectangle src = new((validTex.Width - size) * 0.5f, (validTex.Height - size) * 0.5f, size, size);
            Raylib.DrawTexturePro(validTex, src, rect, Vector2.Zero, 0f, Color.White);
            Raylib.DrawRectangleRoundedLinesEx(rect, round, 8, 1.2f, theme.PanelBorder);
            return;
        }

        // Sleek geometric vinyl / sound emblem fallback
        Color bg = UiTheme.LerpColor(theme.BackgroundBase, theme.PrimaryAccent, theme.IsLightMode ? 0.08f : 0.16f);
        Raylib.DrawRectangleRounded(rect, round, 8, bg);
        Raylib.DrawRectangleRoundedLinesEx(rect, round, 8, 1.1f, theme.PanelBorder);

        Vector2 center = new(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f);
        float outerR = rect.Width * 0.36f;
        float angleDeg = spinWhenPlaying ? (float)(_animTimeSec * 48.0 % 360.0) : 0f;

        Raylib.DrawCircleV(center, outerR, UiTheme.WithAlpha(theme.PrimaryAccent, theme.IsLightMode ? 0.14f : 0.22f));
        Raylib.DrawRing(center, outerR - 3f, outerR, angleDeg, angleDeg + 275f, 28, theme.PrimaryAccent);
        Raylib.DrawRing(center, outerR * 0.45f, outerR * 0.58f, -angleDeg, -angleDeg + 230f, 20, theme.SecondaryAccent);
        Raylib.DrawCircleV(center, outerR * 0.18f, theme.TextPrimary);
    }

    private Texture2D? GetOrLoadThumbnail(LibrarySongEntry entry)
    {
        if (entry.IsBuiltInDemo || !entry.Metadata.HasCoverArt || string.IsNullOrWhiteSpace(entry.CoverFilePath))
            return null;

        if (_thumbnailCache.TryGetValue(entry.Metadata.SongId, out Texture2D cached))
            return cached;

        if (_failedCoverSongIds.Contains(entry.Metadata.SongId))
            return null;

        if (!File.Exists(entry.CoverFilePath))
        {
            _failedCoverSongIds.Add(entry.Metadata.SongId);
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(entry.CoverFilePath);
            if (!TryLoadImageFromBytes(bytes, out Image img))
            {
                _failedCoverSongIds.Add(entry.Metadata.SongId);
                return null;
            }

            try
            {
                if (img.Width > 1024 || img.Height > 1024)
                {
                    float scale = 1024f / Math.Max(img.Width, img.Height);
                    int targetW = Math.Max(16, (int)MathF.Round(img.Width * scale));
                    int targetH = Math.Max(16, (int)MathF.Round(img.Height * scale));
                    Raylib.ImageResize(ref img, targetW, targetH);
                }

                Texture2D tex = Raylib.LoadTextureFromImage(img);
                if (tex.Id == 0 || !Raylib.IsTextureValid(tex))
                {
                    _failedCoverSongIds.Add(entry.Metadata.SongId);
                    return null;
                }

                Raylib.GenTextureMipmaps(ref tex);
                Raylib.SetTextureFilter(tex, TextureFilter.Trilinear);
                Raylib.SetTextureWrap(tex, TextureWrap.Clamp);

                while (_thumbnailCache.Count >= MaxCachedThumbnails && _thumbnailCacheOrder.Count > 0)
                {
                    string oldestId = _thumbnailCacheOrder.Dequeue();
                    if (_thumbnailCache.Remove(oldestId, out Texture2D oldTex) && oldTex.Id != 0 && Raylib.IsTextureValid(oldTex))
                        Raylib.UnloadTexture(oldTex);
                }

                _thumbnailCache[entry.Metadata.SongId] = tex;
                _thumbnailCacheOrder.Enqueue(entry.Metadata.SongId);
                return tex;
            }
            finally
            {
                Raylib.UnloadImage(img);
            }
        }
        catch
        {
            _failedCoverSongIds.Add(entry.Metadata.SongId);
            return null;
        }
    }

    private void EnsureBlurredBackground(LibrarySongEntry entry)
    {
        if (string.Equals(_blurredSongId, entry.Metadata.SongId, StringComparison.OrdinalIgnoreCase))
            return;

        _blurredSongId = entry.Metadata.SongId;
        _hasBlurredBg = false;
        _blurDirty = false;

        if (entry.IsBuiltInDemo ||
            !entry.Metadata.HasCoverArt ||
            string.IsNullOrWhiteSpace(entry.CoverFilePath) ||
            _failedCoverSongIds.Contains(entry.Metadata.SongId) ||
            !File.Exists(entry.CoverFilePath))
        {
            return;
        }

        if (!Raylib.IsShaderValid(_shaders.BlurShader))
            return;

        try
        {
            byte[] bytes = File.ReadAllBytes(entry.CoverFilePath);
            if (!TryLoadImageFromBytes(bytes, out Image img))
            {
                _failedCoverSongIds.Add(entry.Metadata.SongId);
                return;
            }

            Texture2D srcTex;
            try
            {
                srcTex = Raylib.LoadTextureFromImage(img);
            }
            finally
            {
                Raylib.UnloadImage(img);
            }

            if (srcTex.Id == 0 || !Raylib.IsTextureValid(srcTex))
            {
                _failedCoverSongIds.Add(entry.Metadata.SongId);
                return;
            }

            try
            {
                Raylib.SetTextureFilter(srcTex, TextureFilter.Bilinear);
                Raylib.SetTextureWrap(srcTex, TextureWrap.Clamp);

                if (!EnsureBlurRenderTargets())
                    return;

                Vector2 res = new(BlurTargetWidth, BlurTargetHeight);

                // Aspect-fill crop from source cover texture into 16:9 blur target
                float texAspect = (float)srcTex.Width / srcTex.Height;
                float dstAspect = (float)BlurTargetWidth / BlurTargetHeight;
                Rectangle cropSrc;
                if (texAspect > dstAspect)
                {
                    float w = srcTex.Height * dstAspect;
                    cropSrc = new Rectangle((srcTex.Width - w) * 0.5f, 0f, w, srcTex.Height);
                }
                else
                {
                    float h = srcTex.Width / dstAspect;
                    cropSrc = new Rectangle(0f, (srcTex.Height - h) * 0.5f, srcTex.Width, h);
                }

                Rectangle fullDst = new(0f, 0f, BlurTargetWidth, BlurTargetHeight);
                Rectangle fullSrc = new(0f, 0f, BlurTargetWidth, BlurTargetHeight);

                // Even number of FBO passes (4 passes: H -> V -> H -> V) preserves upright V=0 orientation for DrawFullScreenBackdrop.
                RunBlurPass(_blurTargetA, srcTex, cropSrc, fullDst, new Vector2(1f, 0f), res, 3.2f);
                RunBlurPass(_blurTargetB, _blurTargetA.Texture, fullSrc, fullDst, new Vector2(0f, 1f), res, 3.2f);
                RunBlurPass(_blurTargetA, _blurTargetB.Texture, fullSrc, fullDst, new Vector2(1f, 0f), res, 4.5f);
                RunBlurPass(_blurTargetB, _blurTargetA.Texture, fullSrc, fullDst, new Vector2(0f, 1f), res, 4.5f);

                _hasBlurredBg = true;
            }
            finally
            {
                Raylib.UnloadTexture(srcTex);
            }
        }
        catch
        {
            _hasBlurredBg = false;
        }
    }

    private bool EnsureBlurRenderTargets()
    {
        if (_blurTargetsCreated)
            return Raylib.IsRenderTextureValid(_blurTargetA) && Raylib.IsRenderTextureValid(_blurTargetB);

        _blurTargetA = Raylib.LoadRenderTexture(BlurTargetWidth, BlurTargetHeight);
        _blurTargetB = Raylib.LoadRenderTexture(BlurTargetWidth, BlurTargetHeight);
        if (!Raylib.IsRenderTextureValid(_blurTargetA) || !Raylib.IsRenderTextureValid(_blurTargetB))
        {
            if (Raylib.IsRenderTextureValid(_blurTargetA)) Raylib.UnloadRenderTexture(_blurTargetA);
            if (Raylib.IsRenderTextureValid(_blurTargetB)) Raylib.UnloadRenderTexture(_blurTargetB);
            return false;
        }

        Raylib.SetTextureFilter(_blurTargetA.Texture, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(_blurTargetA.Texture, TextureWrap.Clamp);
        Raylib.SetTextureFilter(_blurTargetB.Texture, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(_blurTargetB.Texture, TextureWrap.Clamp);
        _blurTargetsCreated = true;
        return true;
    }

    private void RunBlurPass(
        RenderTexture2D target,
        Texture2D source,
        Rectangle srcRect,
        Rectangle dstRect,
        Vector2 direction,
        Vector2 resolution,
        float radius)
    {
        _shaders.SetBlurUniforms(direction, resolution, radius);
        Rlgl.DrawRenderBatchActive();
        Raylib.BeginTextureMode(target);
        Raylib.ClearBackground(Color.Black);
        Raylib.BeginShaderMode(_shaders.BlurShader);
        Raylib.DrawTexturePro(source, srcRect, dstRect, Vector2.Zero, 0f, Color.White);
        Raylib.EndShaderMode();
        Raylib.EndTextureMode();
    }

    private static bool TryLoadImageFromBytes(byte[] bytes, out Image image)
    {
        image = default;
        if (bytes is null || bytes.Length < 8)
            return false;

        bool isPng = bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        bool isBmp = bytes[0] == 0x42 && bytes[1] == 0x4D;

        // Native Raylib fast path for PNG & BMP (Raylib-cs on Windows ships without JPG codec compiled in)
        if (isPng || isBmp)
        {
            string ext = isPng ? ".png" : ".bmp";
            try
            {
                Image candidate = Raylib.LoadImageFromMemory(ext, bytes);
                if (Raylib.IsImageValid(candidate) && candidate.Width > 0 && candidate.Height > 0)
                {
                    image = candidate;
                    return true;
                }
                Raylib.UnloadImage(candidate);
            }
            catch
            {
                // Fall through to Windows GDI+ decoder.
            }
        }

        // Native Windows GDI+ fallback decodes JPEG (including progressive & ICC-profiled .osz/.mp3 art), GIF, TIFF, PNG, BMP cleanly to BMP
        byte[]? bmpBytes = WindowsImageDecoder.TryDecodeToBmpBytes(bytes);
        if (bmpBytes is not null)
        {
            try
            {
                Image candidate = Raylib.LoadImageFromMemory(".bmp", bmpBytes);
                if (Raylib.IsImageValid(candidate) && candidate.Width > 0 && candidate.Height > 0)
                {
                    image = candidate;
                    return true;
                }
                Raylib.UnloadImage(candidate);
            }
            catch
            {
                // Ignore decode failure.
            }
        }

        return false;
    }

    private void CacheAudio(string songId, CachedSongAudio audio)
    {
        if (_audioCache.TryGetValue(songId, out CachedSongAudio? existing))
        {
            if (audio.Features is null || audio.Tempo is null)
            {
                audio = new CachedSongAudio(
                    audio.StereoPcm,
                    audio.SampleRate,
                    audio.MonoDsp44100 ?? existing.MonoDsp44100,
                    audio.Features ?? existing.Features,
                    audio.Tempo ?? existing.Tempo);
            }
        }
        else
        {
            while (_audioCache.Count >= MaxCachedAudioEntries && _audioCacheOrder.Count > 0)
            {
                string evictId = _audioCacheOrder.Dequeue();
                if (!string.Equals(evictId, _selectedSongId, StringComparison.OrdinalIgnoreCase))
                    _audioCache.Remove(evictId);
            }
            _audioCacheOrder.Enqueue(songId);
        }

        _audioCache[songId] = audio;
    }

    private bool IsBackgroundJobRunning()
    {
        lock (_jobLock)
            return _activeJob is not null;
    }

    private void UpdateJobProgress(BackgroundJobState job, string stageName, float progress01)
    {
        lock (_jobLock)
        {
            job.StageName = stageName;
            job.Progress01 = Math.Clamp(progress01, 0f, 1f);
        }
    }

    private void ShowToast(string message, bool isError)
    {
        _toastMessage = message;
        _toastIsError = isError;
        _toastTimerSec = ToastDurationSec;
    }

    private void EnsureSelectedDifficultyCardVisible(int totalCount)
    {
        if (totalCount <= 3 || _lastDiffCardStride <= 1f || _lastDiffViewportWidth <= 1f)
            return;

        float cardLeft = _selectedBeatmapIndex * _lastDiffCardStride;
        float cardRight = cardLeft + _lastDiffCardStride - 14f;
        float maxScroll = MathF.Max(0f, totalCount * _lastDiffCardStride - 14f - _lastDiffViewportWidth);

        if (cardLeft < _osuDiffScrollOffset)
            _osuDiffScrollOffset = Math.Clamp(cardLeft, 0f, maxScroll);
        else if (cardRight > _osuDiffScrollOffset + _lastDiffViewportWidth)
            _osuDiffScrollOffset = Math.Clamp(cardRight - _lastDiffViewportWidth, 0f, maxScroll);
    }

    private static Color GetStarTierColor(double starRating, UiTheme theme)
    {
        if (theme.Id is VisualThemeId.MonochromeDark or VisualThemeId.MonochromeLight)
            return starRating >= 6.0 ? theme.PrimaryAccent : theme.SecondaryAccent;

        return starRating switch
        {
            < 2.6 => theme.EasyColor,                     // ~2★ Emerald Green
            < 3.6 => theme.NormalColor,                   // ~3★ Electric Cyan / Sky
            < 4.6 => new Color(96, 165, 250, 255),        // ~4★ Vivid Blue
            < 5.6 => theme.SecondaryAccent,               // ~5★ Hot Neon Pink
            < 6.6 => new Color(192, 132, 252, 255),       // ~6★ Electric Violet
            < 7.6 => new Color(251, 146, 60, 255),        // ~7★ Solar Orange
            < 8.5 => new Color(244, 63, 94, 255),         // ~8★ Crimson Rose
            _ => new Color(250, 204, 21, 255)             // ~9★ Radiant Gold (Godmode!)
        };
    }

    private static string TranslateStageName(string rawStage)
    {
        if (rawStage.Contains("Spectrum", StringComparison.OrdinalIgnoreCase))
            return "Separando Harmonia / Percussão...";
        if (rawStage.Contains("Tempo", StringComparison.OrdinalIgnoreCase))
            return "Detectando BPM e Batidas...";
        if (rawStage.StartsWith("Generating ", StringComparison.OrdinalIgnoreCase))
            return "Gerando " + rawStage["Generating ".Length..] + "...";
        if (rawStage.Contains("Complete", StringComparison.OrdinalIgnoreCase))
            return "Finalizando Mapas...";
        return rawStage;
    }

    private double GetEffectiveStarRating(Beatmap map, float speed)
    {
        if (MathF.Abs(speed - 1.0f) <= 0.01f)
            return map.StarRating;

        string key = !string.IsNullOrWhiteSpace(map.Id) ? map.Id : $"{map.DisplayDifficultyName}-{map.Objects.Count}";
        if (string.Equals(_cachedScaledSrMapId, key, StringComparison.Ordinal) &&
            MathF.Abs(_cachedScaledSrRate - speed) < 0.005f)
        {
            return _cachedScaledSrValue;
        }

        _cachedScaledSrMapId = key;
        _cachedScaledSrRate = speed;
        _cachedScaledSrValue = _srCalculator.ComputeStarRating(map, speed);
        return _cachedScaledSrValue;
    }

    private static string FormatFocusLabel(BeatmapFocusMode mode) => mode switch
    {
        BeatmapFocusMode.Vocals => "Voz",
        BeatmapFocusMode.Melody => "Melodia",
        BeatmapFocusMode.Beat => "Batida",
        _ => "Automático"
    };

    private static string FormatBpmLabel(BeatmapSetMetadata metadata, float speed = 1.0f)
    {
        double rate = float.IsFinite(speed) ? Math.Clamp(speed, 0.5, 4.0) : 1.0;
        double min = (metadata.MinBpm > 1.0 ? metadata.MinBpm : 120.0) * rate;
        double max = (metadata.MaxBpm > 1.0 ? metadata.MaxBpm : (metadata.MinBpm > 1.0 ? metadata.MinBpm : 120.0)) * rate;
        if (Math.Abs(max - min) < 1.5)
            return $"{(int)Math.Round(min)} BPM";
        return $"{(int)Math.Round(min)}–{(int)Math.Round(max)} BPM";
    }

    private static float ComputeEnergy(ReadOnlySpan<float> spectrum32)
    {
        float sum = 0f;
        const int count = 12;
        for (int i = 0; i < count && i < spectrum32.Length; i++)
            sum += spectrum32[i];
        return Math.Clamp(sum / count * 1.35f, 0f, 1.25f);
    }

    private static string TrimErrorMessage(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg))
            return "erro desconhecido";
        string singleLine = msg.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 72 ? singleLine[..69] + "..." : singleLine;
    }

    private static void DrawPlayTriangle(Vector2 center, float radius, Color color)
    {
        // Visual CCW winding in screen space (+Y down): top-left -> bottom-left -> right tip
        Vector2 v0 = new(center.X - radius * 0.55f, center.Y - radius * 0.85f);
        Vector2 v1 = new(center.X - radius * 0.55f, center.Y + radius * 0.85f);
        Vector2 v2 = new(center.X + radius * 0.92f, center.Y);
        Raylib.DrawTriangle(v0, v1, v2, color);
    }

    private static void DrawGearIcon(Vector2 center, float radius, Color color)
    {
        for (int i = 0; i < 8; i++)
        {
            float rad = i * (MathF.PI / 4f);
            Vector2 dir = new(MathF.Cos(rad), MathF.Sin(rad));
            Raylib.DrawLineEx(center + dir * (radius * 0.65f), center + dir * (radius * 1.18f), 2.1f, color);
        }
        Raylib.DrawRing(center, radius * 0.42f, radius * 0.78f, 0f, 360f, 18, color);
    }

    private static void ComputeLayout(int screenW, int screenH, Vector2 parallaxOffset, out MenuLayout layout)
    {
        float margin = Math.Clamp(screenW * 0.018f, 16f, 28f);
        float px = Math.Clamp(parallaxOffset.X, -14f, 14f);
        float py = Math.Clamp(parallaxOffset.Y, -10f, 10f);
        float topH = 68f;
        float topY = margin + py * 0.55f;
        Rectangle topBar = new(margin + px * 0.55f, topY, screenW - margin * 2f, topH);

        float settingsW = 112f;
        float importW = 132f;
        float linkW = 132f;
        float rightGap = 8f;

        Rectangle settingsBtn = new(topBar.X + topBar.Width - 14f - settingsW, topBar.Y + 13f, settingsW, 42f);
        Rectangle importBtn = new(settingsBtn.X - rightGap - importW, topBar.Y + 13f, importW, 42f);
        Rectangle linkBtn = new(importBtn.X - rightGap - linkW, topBar.Y + 13f, linkW, 42f);

        float brandReserve = 264f;
        float availableMid = linkBtn.X - (topBar.X + brandReserve) - rightGap;
        float dropW = availableMid >= 420f ? Math.Clamp(availableMid * 0.36f, 130f, 250f) : 0f;
        Rectangle dropHint = dropW > 0f
            ? new Rectangle(linkBtn.X - rightGap - dropW, topBar.Y + 15f, dropW, 38f)
            : new Rectangle(0f, 0f, 0f, 0f);

        float searchMaxX = (dropW > 0f ? dropHint.X : linkBtn.X) - rightGap;
        float searchX = topBar.X + brandReserve;
        float searchW = MathF.Max(140f, searchMaxX - searchX);
        Rectangle searchBox = new(searchX, topBar.Y + 14f, searchW, 40f);

        float bodyY = topBar.Y + topBar.Height + 16f;
        float bodyH = MathF.Max(280f, screenH - margin - bodyY + py * 0.35f);
        float colGap = 18f;
        float leftW = Math.Clamp((screenW - margin * 2f) * 0.355f, 300f, 450f);
        Rectangle leftPanel = new(margin + px, bodyY, leftW, bodyH);
        Rectangle rightPanel = new(margin + leftW + colGap + px, bodyY, screenW - margin * 2f - leftW - colGap, bodyH);

        bool isCompact = screenH < 670 || screenW < 1080;
        layout = new MenuLayout(topBar, searchBox, dropHint, linkBtn, importBtn, settingsBtn, leftPanel, rightPanel, isCompact);
    }

    private sealed record MenuLayout(
        Rectangle TopBar,
        Rectangle SearchBox,
        Rectangle DropHintBadge,
        Rectangle LinkButton,
        Rectangle ImportButton,
        Rectangle SettingsButton,
        Rectangle LeftPanel,
        Rectangle RightPanel,
        bool IsCompact);

    private sealed class CachedSongAudio(
        float[] stereoPcm,
        int sampleRate,
        float[]? monoDsp44100,
        SpectralFeatures? features,
        TempoAnalysisResult? tempo)
    {
        public float[] StereoPcm { get; } = stereoPcm;
        public int SampleRate { get; } = sampleRate;
        public float[]? MonoDsp44100 { get; } = monoDsp44100;
        public SpectralFeatures? Features { get; } = features;
        public TempoAnalysisResult? Tempo { get; } = tempo;
    }

    private sealed record PreviewDecodeResult(string SongId, DecodedMp3? Decoded, string? ErrorMessage);

    private enum CardClickAction
    {
        None,
        Select,
        Delete
    }

    private enum LibrarySortMode
    {
        Recent,
        Title,
        Bpm,
        Stars
    }

    private enum JobKind
    {
        Import,
        ImportOsz,
        Regenerate
    }

    private sealed class BackgroundJobState
    {
        public JobKind Kind { get; init; }
        public string? SourcePath { get; init; }
        public LibrarySongEntry? TargetEntry { get; init; }
        public string StageName { get; set; } = string.Empty;
        public float Progress01 { get; set; }
        public bool Completed { get; set; }
        public string? ErrorMessage { get; set; }
        public DecodedMp3? Decoded { get; set; }
        public BeatmapGenerationResult? Generated { get; set; }
        public ImportedOszBundle? ImportedOsz { get; set; }
        public Dictionary<DifficultyPreset, Beatmap>? RegeneratedBeatmaps { get; set; }
        public List<Beatmap>? RegeneratedAllBeatmaps { get; set; }
        public TempoAnalysisResult? RegeneratedTempo { get; set; }
        public double? RegeneratedPreviewMs { get; set; }
        public BeatmapFocusMode? RegeneratedFocusMode { get; set; }
        public CachedSongAudio? RegenCachedAudio { get; set; }
    }
}
