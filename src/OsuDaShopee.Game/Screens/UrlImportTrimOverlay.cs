using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// In-game overlay for downloading audio from YouTube / Twitter(X) links as MP3,
/// visually trimming Start/End timestamps with waveform preview, and saving as a new beatmap.
/// </summary>
public sealed class UrlImportTrimOverlay : IGameScreen
{
    private const int DragStartSliderId = 7101;
    private const int DragEndSliderId = 7102;

    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly string _workDir;

    private readonly object _dlLock = new();
    private CancellationTokenSource? _dlCts;
    private bool _isDownloading;
    private bool _isTrimming;
    private string? _pendingCompletedPath;
    private BeatmapFocusMode _pendingCompletedFocus;
    private string _dlStage = string.Empty;
    private float _dlProgress;
    private string _errorMessage = string.Empty;

    private string _urlText = string.Empty;
    private bool _urlFocused = true;
    private double _openAnimSec;
    private double _clockSec;
    private int _activeDragId;

    // Downloaded track ready for trimming
    private MediaDownloadResult? _downloaded;
    private DecodedMp3? _decoded;
    private double _startSec;
    private double _endSec;
    private double _totalSec;
    private bool _isPreviewPlaying;
    private readonly float[] _spectrumBars = new float[32];

    private BeatmapFocusMode _focusMode = BeatmapFocusMode.Auto;
    private Action<string, BeatmapFocusMode>? _onReadyToImport;
    private Action? _onClosed;

    public UrlImportTrimOverlay(ThemeManager themes, FontManager fonts, AudioEngine audio, string workDir)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentException.ThrowIfNullOrWhiteSpace(workDir);

        _themes = themes;
        _fonts = fonts;
        _audio = audio;
        _workDir = workDir;
    }

    public void Configure(
        BeatmapFocusMode defaultFocusMode,
        Action<string, BeatmapFocusMode> onReadyToImport,
        Action onClosed)
    {
        CancelDownload();
        _focusMode = defaultFocusMode;
        _onReadyToImport = onReadyToImport;
        _onClosed = onClosed;
        _urlText = string.Empty;
        _urlFocused = true;
        _errorMessage = string.Empty;
        _downloaded = null;
        _decoded = null;
        _isTrimming = false;
        _pendingCompletedPath = null;
        _startSec = 0.0;
        _endSec = 0.0;
        _totalSec = 0.0;
        _isPreviewPlaying = false;
        _activeDragId = 0;
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _openAnimSec = 0.0;
        _audio.StopPreview();
    }

    public void OnExit()
    {
        _audio.StopPreview();
        _isPreviewPlaying = false;
        CancelDownload();
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _openAnimSec += safeDt;
        _clockSec += safeDt;

        _audio.UpdateClock(safeDt * 1000.0);

        // Marshal finished background trim result onto the UI thread safely
        string? readyPath = null;
        BeatmapFocusMode readyFocus = BeatmapFocusMode.Auto;
        lock (_dlLock)
        {
            if (_pendingCompletedPath is not null)
            {
                readyPath = _pendingCompletedPath;
                readyFocus = _pendingCompletedFocus;
                _pendingCompletedPath = null;
                _isTrimming = false;
            }
        }
        if (readyPath is not null)
        {
            var callback = _onReadyToImport;
            _onReadyToImport = null;
            _onClosed?.Invoke();
            callback?.Invoke(readyPath, readyFocus);
            return;
        }

        if (_isPreviewPlaying && _decoded is not null && _audio.Mixer.IsMusicPlaying)
        {
            double curSec = _audio.Clock.CurrentTimeMs / 1000.0;
            if (curSec >= _endSec)
            {
                _audio.Mixer.SeekMs(_startSec * 1000.0);
                _audio.Clock.SeekTo(_startSec * 1000.0, musicAlreadyStarted: true);
            }
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            CloseOverlay();
            return;
        }

        if (_decoded is null && !_isDownloading && _urlFocused)
        {
            HandleUrlTextInput();
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int sw = Math.Max(1, Raylib.GetScreenWidth());
        int sh = Math.Max(1, Raylib.GetScreenHeight());

        float open01 = (float)Math.Clamp(_openAnimSec / 0.18, 0.0, 1.0);
        float eased = UiMotion.OutQuint(open01);

        Raylib.DrawRectangle(0, 0, sw, sh, UiTheme.WithAlpha(Color.Black, 0.65f * eased));

        float modalW = Math.Clamp(sw * 0.78f, 640f, 960f);
        float modalH = Math.Clamp(sh * 0.80f, 480f, 640f);
        Rectangle modal = new((sw - modalW) * 0.5f, (sh - modalH) * 0.5f, modalW, modalH);

        UiPrimitives.DrawGlassPanel(modal, theme, radius: 18f, highlighted: true, alpha: eased);

        Vector2 mouse = Raylib.GetMousePosition();
        float pad = 26f;
        float x = modal.X + pad;
        float w = modal.Width - pad * 2f;

        // Header
        string title = _decoded is null
            ? "Baixar MP3 por Link (YouTube / X / Twitter)"
            : "Recortar Trecho e Criar Novo Mapa";
        _fonts.DrawText(title, new Vector2(x, modal.Y + 20f), 22, UiTheme.WithAlpha(theme.TextPrimary, eased), bold: true);

        Rectangle closeBtn = new(modal.X + modal.Width - pad - 34f, modal.Y + 18f, 34f, 34f);
        if (UiPrimitives.DrawButton(closeBtn, "×", _fonts, theme, isDanger: true, audio: _audio, fontSize: 18, alpha: eased))
        {
            CloseOverlay();
            return;
        }

        float contentY = modal.Y + 68f;
        if (_decoded is null)
        {
            RenderUrlStep(x, contentY, w, modal.Y + modal.Height - contentY - 24f, theme, eased, mouse);
        }
        else
        {
            RenderTrimStep(x, contentY, w, modal.Y + modal.Height - contentY - 24f, theme, eased, mouse);
        }
    }

    private void RenderUrlStep(float x, float y, float w, float h, UiTheme theme, float alpha, Vector2 mouse)
    {
        _fonts.DrawText(
            "Cole o link de uma música do YouTube ou vídeo do X (Twitter). O áudio será baixado em MP3 para você recortar e mapear.",
            new Vector2(x, y),
            14,
            UiTheme.WithAlpha(theme.TextMuted, alpha));

        float boxY = y + 36f;
        float pasteW = 104f;
        float clearW = 90f;
        float gap = 10f;
        Rectangle urlBox = new(x, boxY, w - pasteW - clearW - gap * 2f, 48f);

        bool boxHovered = Raylib.CheckCollisionPointRec(mouse, urlBox);
        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
            _urlFocused = boxHovered;

        float round = UiPrimitives.ComputeRoundness(urlBox, 12f);
        Color boxFill = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, Color.White, 0.45f)
            : UiTheme.LerpColor(theme.PanelFill, Color.Black, 0.25f);
        Raylib.DrawRectangleRounded(urlBox, round, 8, UiTheme.WithAlpha(boxFill, alpha));
        Raylib.DrawRectangleRoundedLinesEx(
            urlBox,
            round,
            8,
            _urlFocused ? 1.8f : 1.1f,
            UiTheme.WithAlpha(_urlFocused ? theme.PrimaryAccent : theme.PanelBorder, alpha));

        string shown = string.IsNullOrEmpty(_urlText)
            ? "https://www.youtube.com/watch?v=...  ou  https://x.com/.../status/..."
            : _fonts.TruncateWithEllipsis(_urlText, 15, urlBox.Width - 26f);
        _fonts.DrawText(
            shown,
            new Vector2(urlBox.X + 14f, urlBox.Y + 15f),
            15,
            UiTheme.WithAlpha(string.IsNullOrEmpty(_urlText) ? theme.TextMuted : theme.TextPrimary, alpha));

        if (_urlFocused && ((int)(_clockSec * 2.0) % 2 == 0) && !string.IsNullOrEmpty(_urlText))
        {
            float cw = _fonts.MeasureText(shown, 15).X;
            Raylib.DrawLineEx(
                new Vector2(urlBox.X + 16f + cw, urlBox.Y + 11f),
                new Vector2(urlBox.X + 16f + cw, urlBox.Y + 37f),
                1.8f,
                UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
        }

        Rectangle pasteBtn = new(urlBox.X + urlBox.Width + gap, boxY, pasteW, 48f);
        if (UiPrimitives.DrawButton(pasteBtn, "Colar", _fonts, theme, audio: _audio, fontSize: 14, enabled: !_isDownloading, alpha: alpha) && !_isDownloading)
        {
            string? clip = Raylib.GetClipboardText_();
            if (!string.IsNullOrWhiteSpace(clip))
            {
                _urlText = clip.Trim();
                _errorMessage = string.Empty;
            }
        }

        Rectangle clearBtn = new(pasteBtn.X + pasteW + gap, boxY, clearW, 48f);
        if (UiPrimitives.DrawButton(clearBtn, "Limpar", _fonts, theme, audio: _audio, fontSize: 14, enabled: !_isDownloading && _urlText.Length > 0, alpha: alpha) && !_isDownloading)
        {
            _urlText = string.Empty;
            _errorMessage = string.Empty;
        }

        // Download progress or action button
        bool downloading;
        string stage;
        float progress;
        lock (_dlLock)
        {
            downloading = _isDownloading;
            stage = _dlStage;
            progress = _dlProgress;
        }

        if (downloading)
        {
            float progY = boxY + 84f;
            _fonts.DrawText(stage, new Vector2(x, progY), 15, UiTheme.WithAlpha(theme.PrimaryAccent, alpha), bold: true);
            Rectangle barTrack = new(x, progY + 28f, w, 14f);
            Raylib.DrawRectangleRounded(barTrack, 0.5f, 8, UiTheme.WithAlpha(theme.PanelBorder, 0.35f * alpha));
            if (progress > 0.02f)
            {
                Raylib.DrawRectangleRounded(
                    new Rectangle(barTrack.X, barTrack.Y, barTrack.Width * Math.Clamp(progress, 0.04f, 1f), barTrack.Height),
                    0.5f,
                    8,
                    UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
            }
        }
        else if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _fonts.DrawText(
                _fonts.TruncateWithEllipsis(_errorMessage, 14, w),
                new Vector2(x, boxY + 72f),
                14,
                UiTheme.WithAlpha(new Color(244, 63, 94, 255), alpha),
                bold: true);
        }

        float btnW = 240f;
        float btnH = 50f;
        Rectangle dlBtn = new(x + w - btnW, y + h - btnH, btnW, btnH);
        bool canDownload = !downloading && MediaUrlDownloader.IsSupportedUrl(_urlText);
        if (UiPrimitives.DrawButton(
                dlBtn,
                downloading ? "Baixando..." : "Baixar MP3",
                _fonts,
                theme,
                isPrimary: true,
                audio: _audio,
                fontSize: 16,
                enabled: canDownload,
                alpha: alpha) && canDownload)
        {
            StartDownload(_urlText);
        }
    }

    private void RenderTrimStep(float x, float y, float w, float h, UiTheme theme, float alpha, Vector2 mouse)
    {
        MediaDownloadResult dl = _downloaded!;
        DecodedMp3 dec = _decoded!;

        _fonts.DrawText(
            _fonts.TruncateWithEllipsis($"{dl.Title}  —  {dl.Artist}", 17, w - 180f, bold: true),
            new Vector2(x, y),
            17,
            UiTheme.WithAlpha(theme.TextPrimary, alpha),
            bold: true);

        _fonts.DrawTextRight(
            $"Duração total: {FormatTime(_totalSec)}",
            new Vector2(x + w, y + 2f),
            13,
            UiTheme.WithAlpha(theme.TextMuted, alpha),
            bold: true);

        // Interactive Waveform with highlighted [Start .. End] region
        float waveY = y + 36f;
        float waveH = 104f;
        Rectangle waveRect = new(x, waveY, w, waveH);

        double curSec = _isPreviewPlaying ? (_audio.Clock.CurrentTimeMs / 1000.0) : _startSec;
        float prog01 = _totalSec > 0.01 ? (float)Math.Clamp(curSec / _totalSec, 0.0, 1.0) : 0f;
        _audio.Mixer.CopySpectrumBars(_spectrumBars);

        float? clickedFrac = UiPrimitives.DrawWaveformWidget(waveRect, dec.Metadata.WaveformPeaks, prog01, _spectrumBars, theme, interactable: true);

        float startFrac = (float)Math.Clamp(_startSec / Math.Max(0.1, _totalSec), 0.0, 1.0);
        float endFrac = (float)Math.Clamp(_endSec / Math.Max(0.1, _totalSec), 0.0, 1.0);
        float sx = waveRect.X + startFrac * waveRect.Width;
        float ex = waveRect.X + endFrac * waveRect.Width;

        // Shade trimmed-out left & right regions
        if (sx > waveRect.X + 1f)
            Raylib.DrawRectangle((int)waveRect.X, (int)waveRect.Y, (int)(sx - waveRect.X), (int)waveRect.Height, new Color(0, 0, 0, 145));
        if (ex < waveRect.X + waveRect.Width - 1f)
            Raylib.DrawRectangle((int)ex, (int)waveRect.Y, (int)(waveRect.X + waveRect.Width - ex), (int)waveRect.Height, new Color(0, 0, 0, 145));

        Raylib.DrawLineEx(new Vector2(sx, waveRect.Y), new Vector2(sx, waveRect.Y + waveRect.Height), 2.6f, theme.EasyColor);
        Raylib.DrawLineEx(new Vector2(ex, waveRect.Y), new Vector2(ex, waveRect.Y + waveRect.Height), 2.6f, theme.SecondaryAccent);

        if (clickedFrac is { } cf)
        {
            double targetSec = Math.Clamp(cf * _totalSec, _startSec, Math.Max(_startSec, _endSec - 0.5));
            _audio.PlayPreview(dec.StereoPlayback, dec.PlaybackSampleRate, targetSec * 1000.0);
            _isPreviewPlaying = true;
        }

        // Start & End time sliders + fine-tune buttons
        float ctrlY = waveY + waveH + 18f;
        float halfW = (w - 16f) * 0.5f;

        double newStart = UiPrimitives.DrawSlider(
            new Rectangle(x, ctrlY, halfW, 52f),
            "Início da Música",
            FormatTime(_startSec),
            (float)_startSec,
            0f,
            (float)Math.Max(1.0, _totalSec - 3.0),
            _fonts,
            theme,
            ref _activeDragId,
            DragStartSliderId,
            alpha);
        if (Math.Abs(newStart - _startSec) > 0.05)
        {
            _startSec = Math.Clamp(newStart, 0.0, Math.Max(0.0, _endSec - 3.0));
        }

        double newEnd = UiPrimitives.DrawSlider(
            new Rectangle(x + halfW + 16f, ctrlY, halfW, 52f),
            "Fim da Música",
            FormatTime(_endSec),
            (float)_endSec,
            3.0f,
            (float)Math.Max(3.0, _totalSec),
            _fonts,
            theme,
            ref _activeDragId,
            DragEndSliderId,
            alpha);
        if (Math.Abs(newEnd - _endSec) > 0.05)
        {
            _endSec = Math.Clamp(newEnd, Math.Min(_totalSec, _startSec + 3.0), _totalSec);
        }

        // Fine-tune +/- 5s buttons & selected duration readout
        float fineY = ctrlY + 60f;
        float fbW = 52f;
        float fbH = 30f;
        if (UiPrimitives.DrawButton(new Rectangle(x, fineY, fbW, fbH), "-5s", _fonts, theme, fontSize: 12, audio: _audio, alpha: alpha))
            _startSec = Math.Clamp(_startSec - 5.0, 0.0, Math.Max(0.0, _endSec - 3.0));
        if (UiPrimitives.DrawButton(new Rectangle(x + fbW + 6f, fineY, fbW, fbH), "+5s", _fonts, theme, fontSize: 12, audio: _audio, alpha: alpha))
            _startSec = Math.Clamp(_startSec + 5.0, 0.0, Math.Max(0.0, _endSec - 3.0));

        if (UiPrimitives.DrawButton(new Rectangle(x + halfW + 16f, fineY, fbW, fbH), "-5s", _fonts, theme, fontSize: 12, audio: _audio, alpha: alpha))
            _endSec = Math.Clamp(_endSec - 5.0, Math.Min(_totalSec, _startSec + 3.0), _totalSec);
        if (UiPrimitives.DrawButton(new Rectangle(x + halfW + 16f + fbW + 6f, fineY, fbW, fbH), "+5s", _fonts, theme, fontSize: 12, audio: _audio, alpha: alpha))
            _endSec = Math.Clamp(_endSec + 5.0, Math.Min(_totalSec, _startSec + 3.0), _totalSec);

        string previewBtnText = _isPreviewPlaying ? "|| Pausar Trecho" : "▶ Ouvir Trecho";
        Rectangle prevBtn = new(x + w - 168f, fineY, 168f, fbH);
        if (UiPrimitives.DrawButton(prevBtn, previewBtnText, _fonts, theme, isSelected: _isPreviewPlaying, accentOverride: theme.PrimaryAccent, fontSize: 13, audio: _audio, alpha: alpha))
        {
            if (_isPreviewPlaying)
            {
                _audio.StopPreview();
                _isPreviewPlaying = false;
            }
            else
            {
                _audio.PlayPreview(dec.StereoPlayback, dec.PlaybackSampleRate, _startSec * 1000.0);
                _isPreviewPlaying = true;
            }
        }

        // Focus Mode selector
        float focusY = fineY + 46f;
        _fonts.DrawText($"MARCADOR DE GERAÇÃO  (Duração do mapa: {FormatTime(_endSec - _startSec)})", new Vector2(x, focusY), 12, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        float fY = focusY + 20f;
        float fGap = 8f;
        float fW = (w - fGap * 3f) / 4f;
        (BeatmapFocusMode Mode, string Label, Color Accent)[] markers =
        [
            (BeatmapFocusMode.Auto, "Automático", theme.PrimaryAccent),
            (BeatmapFocusMode.Vocals, "Voz", theme.SecondaryAccent),
            (BeatmapFocusMode.Melody, "Melodia", new Color(192, 132, 252, 255)),
            (BeatmapFocusMode.Beat, "Batida", new Color(0xFF, 0xCC, 0x22, 255))
        ];
        for (int i = 0; i < markers.Length; i++)
        {
            var m = markers[i];
            if (UiPrimitives.DrawButton(
                    new Rectangle(x + i * (fW + fGap), fY, fW, 34f),
                    m.Label,
                    _fonts,
                    theme,
                    isSelected: _focusMode == m.Mode,
                    accentOverride: m.Accent,
                    fontSize: 13,
                    audio: _audio,
                    alpha: alpha))
            {
                _focusMode = m.Mode;
            }
        }

        // Bottom actions: Back to URL / Save & Generate Map
        bool trimmingNow;
        lock (_dlLock) trimmingNow = _isTrimming;

        if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _fonts.DrawText(
                _fonts.TruncateWithEllipsis(_errorMessage, 13, w),
                new Vector2(x, y + h - 72f),
                13,
                UiTheme.WithAlpha(new Color(244, 63, 94, 255), alpha),
                bold: true);
        }

        float btnH = 48f;
        float btnY = y + h - btnH;
        if (UiPrimitives.DrawButton(new Rectangle(x, btnY, 170f, btnH), "← Outro Link", _fonts, theme, audio: _audio, fontSize: 14, enabled: !trimmingNow, alpha: alpha) && !trimmingNow)
        {
            _audio.StopPreview();
            _isPreviewPlaying = false;
            _decoded = null;
            _downloaded = null;
            _errorMessage = string.Empty;
            return;
        }

        Rectangle saveBtn = new(x + w - 260f, btnY, 260f, btnH);
        string saveLabel = trimmingNow ? "Recortando áudio..." : "Salvar & Gerar Mapa";
        if (UiPrimitives.DrawButton(saveBtn, saveLabel, _fonts, theme, isPrimary: true, audio: _audio, fontSize: 16, enabled: !trimmingNow, alpha: alpha) && !trimmingNow)
        {
            _audio.StopPreview();
            _isPreviewPlaying = false;
            _errorMessage = string.Empty;

            bool needsTrim = _startSec > 0.25 || _endSec < _totalSec - 0.25;
            if (!needsTrim)
            {
                var callback = _onReadyToImport;
                var focus = _focusMode;
                _onReadyToImport = null;
                _onClosed?.Invoke();
                callback?.Invoke(dl.Mp3Path, focus);
                return;
            }

            StartAsyncTrim(dec, dl, _startSec, _endSec, _focusMode);
        }
    }

    private void StartAsyncTrim(
        DecodedMp3 dec,
        MediaDownloadResult dl,
        double startSec,
        double endSec,
        BeatmapFocusMode focusMode)
    {
        lock (_dlLock)
        {
            _isTrimming = true;
            _pendingCompletedPath = null;
        }

        _ = Task.Run(() =>
        {
            try
            {
                string trimmedPath = Path.Combine(_workDir, $"trimmed_{Guid.NewGuid():N}.mp3");
                AudioTrimmer.TrimToMp3(dec.StereoPlayback, dec.PlaybackSampleRate, startSec, endSec, trimmedPath, dl.Title, dl.Artist);
                lock (_dlLock)
                {
                    _pendingCompletedPath = trimmedPath;
                    _pendingCompletedFocus = focusMode;
                    _isTrimming = false;
                }
            }
            catch (Exception ex)
            {
                lock (_dlLock)
                {
                    _isTrimming = false;
                    _errorMessage = $"Erro ao recortar áudio: {ex.Message}";
                }
            }
        });
    }

    private void StartDownload(string url)
    {
        CancelDownload();
        _errorMessage = string.Empty;
        _dlCts = new CancellationTokenSource();
        CancellationToken ct = _dlCts.Token;

        lock (_dlLock)
        {
            _isDownloading = true;
            _dlStage = "Preparando download...";
            _dlProgress = 0.05f;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                MediaDownloadResult result = await MediaUrlDownloader.DownloadAsMp3Async(
                    url,
                    _workDir,
                    (msg, p) =>
                    {
                        lock (_dlLock)
                        {
                            _dlStage = msg;
                            _dlProgress = p;
                        }
                    },
                    ct).ConfigureAwait(false);

                DecodedMp3 decoded = Mp3Decoder.Decode(result.Mp3Path, _audio.SampleRate);
                lock (_dlLock)
                {
                    _downloaded = result;
                    _decoded = decoded;
                    _totalSec = Math.Max(3.0, decoded.Metadata.DurationMs / 1000.0);
                    _startSec = 0.0;
                    _endSec = _totalSec;
                    _isDownloading = false;
                }
            }
            catch (OperationCanceledException)
            {
                lock (_dlLock) { _isDownloading = false; }
            }
            catch (Exception ex)
            {
                lock (_dlLock)
                {
                    _isDownloading = false;
                    _errorMessage = ex.Message;
                }
            }
        }, ct);
    }

    private void HandleUrlTextInput()
    {
        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.V))
        {
            string? clip = Raylib.GetClipboardText_();
            if (!string.IsNullOrWhiteSpace(clip))
            {
                _urlText = clip.Trim();
                _errorMessage = string.Empty;
            }
            return;
        }

        int ch;
        while ((ch = Raylib.GetCharPressed()) > 0)
        {
            if (_urlText.Length < 260 && ch >= 32 && ch != 127)
            {
                _urlText += char.ConvertFromUtf32(ch);
                _errorMessage = string.Empty;
            }
        }

        if ((Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) && _urlText.Length > 0)
        {
            _urlText = _urlText[..^1];
            _errorMessage = string.Empty;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) && MediaUrlDownloader.IsSupportedUrl(_urlText))
        {
            StartDownload(_urlText);
        }
    }

    private void CancelDownload()
    {
        try
        {
            _dlCts?.Cancel();
            _dlCts?.Dispose();
        }
        catch
        {
            // Ignore cancellation errors.
        }
        _dlCts = null;
        lock (_dlLock)
            _isDownloading = false;
    }

    private void CloseOverlay()
    {
        _audio.StopPreview();
        _isPreviewPlaying = false;
        CancelDownload();
        _onClosed?.Invoke();
    }

    private static string FormatTime(double sec)
    {
        int s = Math.Max(0, (int)Math.Round(sec));
        return $"{s / 60:D2}:{s % 60:D2}";
    }
}
