using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Post-play results screen featuring animated Grade Emblem, accuracy/combo/judgment cards,
/// Hit Error distribution graph across [-w50, +w50] with signed mean and UR readout, and Retry/Back controls.
/// </summary>
public sealed class ResultsScreen : IGameScreen
{
    private const int HistogramBinCount = 33;

    private readonly PlayScoreRecord _record;
    private readonly BeatmapSetMetadata _metadata;
    private readonly Beatmap _beatmap;
    private readonly double[] _hitErrors;
    private readonly int[] _histogramBins = new int[HistogramBinCount];
    private readonly int _maxBinCount;
    private readonly double _meanErrorMs;
    private readonly double _stdDevMs;
    private readonly double _w300;
    private readonly double _w100;
    private readonly double _w50;

    private readonly Texture2D? _blurredBg;
    private readonly ThemeManager _themes;
    private readonly ShaderLibrary _shaders;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly UserSettings _settings;
    private readonly Action _onRetry;
    private readonly Action _onBackToMenu;
    private readonly Action? _onWatchReplay;

    private readonly float[] _spectrumBars = new float[32];
    private readonly bool[] _hovered = new bool[3];
    private double _animSec;
    private double _bgTimeSec;
    private bool _actionTriggered;

    public ResultsScreen(
        PlayScoreRecord record,
        BeatmapSetMetadata metadata,
        Beatmap beatmap,
        IReadOnlyList<double> hitErrorsMs,
        Texture2D? blurredBackgroundTexture,
        ThemeManager themes,
        ShaderLibrary shaders,
        FontManager fonts,
        AudioEngine audio,
        UserSettings settings,
        Action onRetry,
        Action onBackToMenu,
        Action? onWatchReplay = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(beatmap);
        ArgumentNullException.ThrowIfNull(hitErrorsMs);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(shaders);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(onRetry);
        ArgumentNullException.ThrowIfNull(onBackToMenu);

        _record = record;
        _metadata = metadata;
        _beatmap = beatmap;
        _blurredBg = blurredBackgroundTexture;
        _themes = themes;
        _shaders = shaders;
        _fonts = fonts;
        _audio = audio;
        _settings = settings;
        _onRetry = onRetry;
        _onBackToMenu = onBackToMenu;
        _onWatchReplay = onWatchReplay;

        (_w300, _w100, _w50, _) = DifficultyMetrics.HitWindowsMs(beatmap.Od);

        _hitErrors = new double[hitErrorsMs.Count];
        double sum = 0.0;
        int finiteCount = 0;
        for (int i = 0; i < hitErrorsMs.Count; i++)
        {
            double e = hitErrorsMs[i];
            _hitErrors[i] = e;
            if (double.IsFinite(e))
            {
                sum += e;
                finiteCount++;
            }
        }

        if (finiteCount > 0)
        {
            _meanErrorMs = sum / finiteCount;
            double varSum = 0.0;
            for (int i = 0; i < _hitErrors.Length; i++)
            {
                double e = _hitErrors[i];
                if (!double.IsFinite(e))
                    continue;

                double diff = e - _meanErrorMs;
                varSum += diff * diff;

                double norm = (e + _w50) / (2.0 * Math.Max(1.0, _w50));
                int bin = Math.Clamp((int)Math.Floor(norm * HistogramBinCount), 0, HistogramBinCount - 1);
                _histogramBins[bin]++;
                if (_histogramBins[bin] > _maxBinCount)
                    _maxBinCount = _histogramBins[bin];
            }

            _stdDevMs = Math.Sqrt(varSum / finiteCount);
        }
        else
        {
            _meanErrorMs = record.MeanHitErrorMs;
            _stdDevMs = 0.0;
        }
    }

    public void OnEnter()
    {
        _animSec = 0.0;
        _actionTriggered = false;
        Array.Clear(_hovered);
        Raylib.EnableCursor();
    }

    public void OnExit()
    {
        // BlurredBackgroundTexture is owned by caller/song screen; never unloaded here.
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _animSec += safeDt;
        _bgTimeSec += safeDt;

        if (_actionTriggered)
            return;

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            _actionTriggered = true;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onBackToMenu();
            return;
        }

        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        ComputeLayout(screenW, screenH, _onWatchReplay is not null, out _, out _, out _, out Rectangle replayBtn, out Rectangle retryBtn, out Rectangle backBtn);
        Vector2 mouse = Raylib.GetMousePosition();

        if (_onWatchReplay is not null && ScreenUiHelper.UpdateButtonInput(replayBtn, mouse, _audio, ref _hovered[2]))
        {
            _actionTriggered = true;
            _onWatchReplay();
            return;
        }

        if (ScreenUiHelper.UpdateButtonInput(retryBtn, mouse, _audio, ref _hovered[0]))
        {
            _actionTriggered = true;
            _onRetry();
            return;
        }

        if (ScreenUiHelper.UpdateButtonInput(backBtn, mouse, _audio, ref _hovered[1]))
        {
            _actionTriggered = true;
            _onBackToMenu();
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float energy = ScreenUiHelper.ComputeSpectrumEnergy(_audio, _spectrumBars);
        float bgDim = Math.Clamp(Math.Max(0.42f, _settings.BackgroundDim * 0.85f), 0f, 1f);
        ScreenUiHelper.DrawFullScreenBackdrop(_blurredBg, _shaders, theme, (float)_bgTimeSec, energy, bgDim, screenW, screenH);

        float entrance = (float)Math.Clamp(_animSec / 0.40, 0.0, 1.0);
        float eased = 1f - (1f - entrance) * (1f - entrance) * (1f - entrance);

        ComputeLayout(screenW, screenH, _onWatchReplay is not null, out Rectangle panel, out Rectangle gradeRect, out Rectangle statsRect, out Rectangle replayBtn, out Rectangle retryBtn, out Rectangle backBtn);

        ScreenUiHelper.DrawGlassPanel(panel, 0.04f, theme, eased);

        // Header bar
        Color diffColor = ScreenUiHelper.GetDifficultyColor(_beatmap.Difficulty, theme);
        float headerX = panel.X + 28f;
        float headerY = panel.Y + 22f;
        float titleMaxW = panel.Width - 380f;
        string title = _fonts.TruncateWithEllipsis(_metadata.Title, 28, titleMaxW, bold: true);
        _fonts.DrawText(title, new Vector2(headerX, headerY), 28, UiTheme.WithAlpha(theme.TextPrimary, eased), bold: true);

        string artistLine = _fonts.TruncateWithEllipsis(
            string.IsNullOrWhiteSpace(_metadata.Artist) ? "Artista Desconhecido" : _metadata.Artist,
            16,
            titleMaxW);
        _fonts.DrawText(artistLine, new Vector2(headerX, headerY + 34f), 16, UiTheme.WithAlpha(theme.TextMuted, eased));

        // Difficulty + Star badge + PP + Mods pills on top-right of panel
        string badgeText = $"{_beatmap.DisplayDifficultyName}  ·  ★ {_beatmap.StarRating:F2}";
        Vector2 badgeSize = _fonts.MeasureText(badgeText, 14, bold: true);
        float badgeW = badgeSize.X + 24f;
        Rectangle badgeRect = new(panel.X + panel.Width - 28f - badgeW, headerY + 6f, badgeW, 34f);
        Raylib.DrawRectangleRounded(badgeRect, 0.45f, 8, UiTheme.WithAlpha(diffColor, (theme.IsLightMode ? 0.14f : 0.22f) * eased));
        Raylib.DrawRectangleRoundedLinesEx(badgeRect, 0.45f, 8, 1.4f, UiTheme.WithAlpha(diffColor, 0.85f * eased));
        _fonts.DrawTextCentered(
            badgeText,
            new Vector2(badgeRect.X + badgeRect.Width * 0.5f, badgeRect.Y + badgeRect.Height * 0.5f),
            14,
            UiTheme.WithAlpha(theme.IsLightMode ? theme.TextPrimary : diffColor, eased),
            bold: true);

        string ppText = $"{_record.Pp:F0} pp";
        Vector2 ppSize = _fonts.MeasureText(ppText, 14, bold: true);
        float ppW = ppSize.X + 22f;
        Rectangle ppRect = new(badgeRect.X - ppW - 10f, headerY + 6f, ppW, 34f);
        Color ppCol = theme.PrimaryAccent;
        Raylib.DrawRectangleRounded(ppRect, 0.45f, 8, UiTheme.WithAlpha(ppCol, (theme.IsLightMode ? 0.14f : 0.22f) * eased));
        Raylib.DrawRectangleRoundedLinesEx(ppRect, 0.45f, 8, 1.3f, UiTheme.WithAlpha(ppCol, 0.85f * eased));
        _fonts.DrawTextCentered(
            ppText,
            new Vector2(ppRect.X + ppRect.Width * 0.5f, ppRect.Y + ppRect.Height * 0.5f),
            14,
            UiTheme.WithAlpha(theme.IsLightMode ? theme.TextPrimary : ppCol, eased),
            bold: true);

        if (!string.IsNullOrWhiteSpace(_record.ModsLabel))
        {
            string modsText = _record.ModsLabel;
            Vector2 modSize = _fonts.MeasureText(modsText, 13, bold: true);
            float modW = modSize.X + 20f;
            Rectangle modRect = new(ppRect.X - modW - 10f, headerY + 7f, modW, 32f);
            Color modCol = theme.SecondaryAccent;
            Raylib.DrawRectangleRounded(modRect, 0.45f, 8, UiTheme.WithAlpha(modCol, (theme.IsLightMode ? 0.14f : 0.22f) * eased));
            Raylib.DrawRectangleRoundedLinesEx(modRect, 0.45f, 8, 1.2f, UiTheme.WithAlpha(modCol, 0.82f * eased));
            _fonts.DrawTextCentered(
                modsText,
                new Vector2(modRect.X + modRect.Width * 0.5f, modRect.Y + modRect.Height * 0.5f),
                13,
                UiTheme.WithAlpha(theme.IsLightMode ? theme.TextPrimary : modCol, eased),
                bold: true);
        }

        // Left Card: Grade Emblem + Accuracy + Max Combo
        DrawGradeSection(gradeRect, theme, eased);

        // Right Column: Score + 300/100/50/Miss + Hit Error Graph
        DrawStatsSection(statsRect, theme, eased);

        // Action Buttons
        if (_onWatchReplay is not null)
        {
            ScreenUiHelper.DrawButtonVisual(replayBtn, "Assistir Replay", _fonts, theme, _hovered[2], isPrimary: false, isDanger: false, alpha: eased);
        }
        ScreenUiHelper.DrawButtonVisual(retryBtn, "Jogar Novamente", _fonts, theme, _hovered[0], isPrimary: true, isDanger: false, alpha: eased);
        ScreenUiHelper.DrawButtonVisual(backBtn, "Voltar às Músicas", _fonts, theme, _hovered[1], isPrimary: false, isDanger: false, alpha: eased);
    }

    private void DrawGradeSection(Rectangle rect, UiTheme theme, float alpha)
    {
        Raylib.DrawRectangleRounded(
            rect,
            0.06f,
            10,
            UiTheme.WithAlpha(theme.BackgroundBase, (theme.IsLightMode ? 0.55f : 0.42f) * alpha));
        Raylib.DrawRectangleRoundedLinesEx(rect, 0.06f, 10, 1.2f, UiTheme.WithAlpha(theme.PanelBorder, 0.75f * alpha));

        Vector2 emblemCenter = new(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.40f);
        float ringRadius = Math.Min(rect.Width, rect.Height) * 0.28f;

        Color gradeColor = GetGradeColor(_record.Grade, theme);
        float popT = (float)Math.Clamp(_animSec / 0.50, 0.0, 1.0);
        float popScale = 1.45f - 0.45f * (1f - MathF.Pow(1f - popT, 3f));
        float pulse = 1f + 0.025f * MathF.Sin((float)_animSec * 2.6f);
        float activeRingRadius = ringRadius * popScale * pulse;

        if (!theme.IsLightMode && Raylib.IsShaderValid(_shaders.SdfRingShader))
        {
            _shaders.SetSdfRingUniforms(0.055f, 0.85f, ShaderLibrary.SdfRingRadiusNorm);
            float quad = activeRingRadius * 2f * ShaderLibrary.SdfRingQuadScale;
            Raylib.BeginShaderMode(_shaders.SdfRingShader);
            Raylib.DrawTexturePro(
                _shaders.WhiteTexture,
                new Rectangle(0f, 0f, 1f, 1f),
                new Rectangle(emblemCenter.X, emblemCenter.Y, quad, quad),
                new Vector2(quad * 0.5f, quad * 0.5f),
                0f,
                UiTheme.WithAlpha(gradeColor, alpha));
            Raylib.EndShaderMode();
        }
        else
        {
            Raylib.DrawRing(
                emblemCenter,
                activeRingRadius - 5f,
                activeRingRadius,
                0f,
                360f,
                48,
                UiTheme.WithAlpha(gradeColor, alpha));
        }

        string gradeLabel = _record.Grade.ToString();
        int gradeFontSize = gradeLabel.Length > 1 ? 82 : 96;
        if (!theme.IsLightMode)
        {
            _fonts.DrawTextCentered(
                gradeLabel,
                emblemCenter + new Vector2(0f, 3f),
                gradeFontSize,
                new Color((byte)0, (byte)0, (byte)0, (byte)(120 * alpha)),
                bold: true);
        }
        _fonts.DrawTextCentered(gradeLabel, emblemCenter, gradeFontSize, UiTheme.WithAlpha(gradeColor, alpha), bold: true);

        _fonts.DrawTextCentered(
            "CLASSIFICAÇÃO",
            new Vector2(emblemCenter.X, rect.Y + 26f),
            13,
            UiTheme.WithAlpha(theme.TextMuted, alpha),
            bold: true);

        // Accuracy & Max Combo sub-pills
        float subY = rect.Y + rect.Height - 98f;
        float subW = (rect.Width - 42f) * 0.5f;
        Rectangle accBox = new(rect.X + 14f, subY, subW, 78f);
        Rectangle comboBox = new(accBox.X + subW + 14f, subY, subW, 78f);

        DrawMiniMetric(accBox, "PRECISÃO", $"{_record.Accuracy:F2}%", theme.PrimaryAccent, theme, alpha);
        DrawMiniMetric(comboBox, "COMBO MÁX", $"{_record.MaxCombo}x", theme.SecondaryAccent, theme, alpha);
    }

    private void DrawStatsSection(Rectangle rect, UiTheme theme, float alpha)
    {
        // Rolling Score Hero Card
        float roll = (float)Math.Clamp(_animSec / 0.55, 0.0, 1.0);
        float rollEased = 1f - MathF.Pow(1f - roll, 3f);
        long shownScore = (long)Math.Round(_record.Score * rollEased);

        Rectangle scoreBox = new(rect.X, rect.Y, rect.Width, 88f);
        Raylib.DrawRectangleRounded(
            scoreBox,
            0.14f,
            10,
            UiTheme.WithAlpha(theme.BackgroundBase, (theme.IsLightMode ? 0.55f : 0.42f) * alpha));
        Raylib.DrawRectangleRoundedLinesEx(scoreBox, 0.14f, 10, 1.2f, UiTheme.WithAlpha(theme.PanelBorder, 0.75f * alpha));

        _fonts.DrawText("PONTUAÇÃO TOTAL", new Vector2(scoreBox.X + 20f, scoreBox.Y + 14f), 13, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        _fonts.DrawTextRight(
            ScreenUiHelper.FormatScore8(shownScore),
            new Vector2(scoreBox.X + scoreBox.Width - 22f, scoreBox.Y + 28f),
            44,
            UiTheme.WithAlpha(theme.TextPrimary, alpha),
            bold: true);

        // 4 Judgment Cards: 300 / 100 / 50 / Miss
        float cardsY = scoreBox.Y + scoreBox.Height + 14f;
        float cardsH = 92f;
        float gap = 12f;
        float cardW = (rect.Width - gap * 3f) / 4f;

        Color col300 = theme.IsLightMode ? theme.PrimaryAccent : new Color(0, 229, 255, 255);
        Color col100 = theme.IsLightMode ? theme.SecondaryAccent : new Color(52, 211, 153, 255);
        Color col50 = theme.IsLightMode ? new Color(100, 116, 139, 255) : new Color(250, 204, 21, 255);
        Color colMiss = theme.IsLightMode ? new Color(185, 28, 28, 255) : new Color(244, 63, 94, 255);
        if (_themes.Current.Id == VisualThemeId.MonochromeDark)
        {
            col300 = Color.White;
            col100 = new Color(203, 213, 225, 255);
            col50 = new Color(148, 163, 184, 255);
        }

        DrawJudgmentCard(new Rectangle(rect.X, cardsY, cardW, cardsH), "300", _record.Count300, col300, theme, alpha);
        DrawJudgmentCard(new Rectangle(rect.X + (cardW + gap), cardsY, cardW, cardsH), "100", _record.Count100, col100, theme, alpha);
        DrawJudgmentCard(new Rectangle(rect.X + 2f * (cardW + gap), cardsY, cardW, cardsH), "50", _record.Count50, col50, theme, alpha);
        DrawJudgmentCard(new Rectangle(rect.X + 3f * (cardW + gap), cardsY, cardW, cardsH), "MISS", _record.CountMiss, colMiss, theme, alpha);

        // Hit Error Distribution Graph
        float graphY = cardsY + cardsH + 14f;
        float graphH = Math.Max(140f, rect.Y + rect.Height - graphY);
        DrawHitErrorGraph(new Rectangle(rect.X, graphY, rect.Width, graphH), theme, alpha);
    }

    private void DrawMiniMetric(Rectangle rect, string label, string value, Color accent, UiTheme theme, float alpha)
    {
        Raylib.DrawRectangleRounded(
            rect,
            0.20f,
            8,
            UiTheme.WithAlpha(theme.PanelFill, 0.85f * alpha));
        Raylib.DrawRectangleRoundedLinesEx(rect, 0.20f, 8, 1f, UiTheme.WithAlpha(accent, 0.55f * alpha));

        _fonts.DrawTextCentered(label, new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 20f), 12, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        _fonts.DrawTextCentered(value, new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 50f), 24, UiTheme.WithAlpha(theme.TextPrimary, alpha), bold: true);
    }

    private void DrawJudgmentCard(Rectangle rect, string label, int count, Color accent, UiTheme theme, float alpha)
    {
        Raylib.DrawRectangleRounded(
            rect,
            0.16f,
            8,
            UiTheme.WithAlpha(theme.BackgroundBase, (theme.IsLightMode ? 0.55f : 0.42f) * alpha));
        Raylib.DrawRectangleRoundedLinesEx(rect, 0.16f, 8, 1.1f, UiTheme.WithAlpha(theme.PanelBorder, 0.70f * alpha));

        Raylib.DrawRectangleRounded(
            new Rectangle(rect.X + 14f, rect.Y + 8f, rect.Width - 28f, 4f),
            0.5f,
            4,
            UiTheme.WithAlpha(accent, alpha));

        _fonts.DrawTextCentered(label, new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 30f), 15, UiTheme.WithAlpha(accent, alpha), bold: true);
        _fonts.DrawTextCentered(count.ToString(), new Vector2(rect.X + rect.Width * 0.5f, rect.Y + 62f), 26, UiTheme.WithAlpha(theme.TextPrimary, alpha), bold: true);
    }

    private void DrawHitErrorGraph(Rectangle rect, UiTheme theme, float alpha)
    {
        Raylib.DrawRectangleRounded(
            rect,
            0.08f,
            10,
            UiTheme.WithAlpha(theme.BackgroundBase, (theme.IsLightMode ? 0.55f : 0.42f) * alpha));
        Raylib.DrawRectangleRoundedLinesEx(rect, 0.08f, 10, 1.1f, UiTheme.WithAlpha(theme.PanelBorder, 0.75f * alpha));

        const string titleText = "Distribuição de Erro (ms)";
        float titleMaxW = Math.Max(40f, rect.Width - 36f);
        string safeTitle = _fonts.TruncateWithEllipsis(titleText, 15, titleMaxW, bold: true);
        _fonts.DrawText(safeTitle, new Vector2(rect.X + 18f, rect.Y + 12f), 15, UiTheme.WithAlpha(theme.TextPrimary, alpha), bold: true);

        string meanDesc;
        if (_hitErrors.Length == 0)
            meanDesc = "Sem acertos cronometrados";
        else if (_meanErrorMs < -0.5)
            meanDesc = $"Média: {_meanErrorMs:F1} ms (adiantado)";
        else if (_meanErrorMs > 0.5)
            meanDesc = $"Média: +{_meanErrorMs:F1} ms (atrasado)";
        else
            meanDesc = $"Média: {_meanErrorMs:F1} ms (no tempo)";

        double ur = _stdDevMs * 10.0;
        string rightReadout = _hitErrors.Length > 0
            ? $"{meanDesc}   |   UR {ur:F0} (σ {_stdDevMs:F1} ms)"
            : meanDesc;

        Vector2 titleSize = _fonts.MeasureText(safeTitle, 15, bold: true);
        Vector2 readoutSize = _fonts.MeasureText(rightReadout, 13);
        bool stackedHeader = rect.Width < 540f || titleSize.X + readoutSize.X + 48f > rect.Width;

        if (stackedHeader)
        {
            string safeReadout = _fonts.TruncateWithEllipsis(rightReadout, 13, Math.Max(40f, rect.Width - 36f));
            _fonts.DrawText(safeReadout, new Vector2(rect.X + 18f, rect.Y + 32f), 13, UiTheme.WithAlpha(theme.TextMuted, alpha));
        }
        else
        {
            _fonts.DrawTextRight(rightReadout, new Vector2(rect.X + rect.Width - 18f, rect.Y + 14f), 13, UiTheme.WithAlpha(theme.TextMuted, alpha));
        }

        float padX = 24f;
        float plotX = rect.X + padX;
        float plotW = Math.Max(40f, rect.Width - padX * 2f);
        float plotY = rect.Y + (stackedHeader ? 58f : 44f);
        float plotH = Math.Max(44f, rect.Height - (stackedHeader ? 90f : 76f));
        float centerX = plotX + plotW * 0.5f;

        double safeW50 = Math.Max(1.0, _w50);
        float frac100 = (float)Math.Clamp(_w100 / safeW50, 0.0, 1.0);
        float frac300 = (float)Math.Clamp(_w300 / safeW50, 0.0, 1.0);

        // Background accuracy bands [-w50..+w50]
        Color band50 = theme.IsLightMode ? new Color(217, 119, 6, 28) : new Color(234, 179, 8, 34);
        Color band100 = theme.IsLightMode ? new Color(16, 185, 129, 34) : new Color(52, 211, 153, 40);
        Color band300 = theme.IsLightMode ? new Color(15, 23, 42, 32) : UiTheme.WithAlpha(theme.PrimaryAccent, 0.16f);

        Raylib.DrawRectangle((int)plotX, (int)plotY, (int)plotW, (int)plotH, UiTheme.WithAlpha(band50, alpha));
        float w100Px = plotW * frac100;
        Raylib.DrawRectangle((int)(centerX - w100Px * 0.5f), (int)plotY, (int)w100Px, (int)plotH, UiTheme.WithAlpha(band100, alpha));
        float w300Px = plotW * frac300;
        Raylib.DrawRectangle((int)(centerX - w300Px * 0.5f), (int)plotY, (int)w300Px, (int)plotH, UiTheme.WithAlpha(band300, alpha));

        // Center 0ms axis
        Raylib.DrawLineEx(
            new Vector2(centerX, plotY),
            new Vector2(centerX, plotY + plotH),
            1.5f,
            UiTheme.WithAlpha(theme.TextPrimary, 0.45f * alpha));

        // Histogram bars
        if (_maxBinCount > 0)
        {
            float binW = plotW / HistogramBinCount;
            for (int b = 0; b < HistogramBinCount; b++)
            {
                int count = _histogramBins[b];
                if (count <= 0)
                    continue;

                float normH = (float)count / _maxBinCount;
                float barH = Math.Max(4f, normH * (plotH - 8f));
                float bx = plotX + b * binW + 1.5f;
                float bw = Math.Max(2f, binW - 3f);

                double binCenterMs = -_w50 + ((b + 0.5) / HistogramBinCount) * (2.0 * _w50);
                double absMs = Math.Abs(binCenterMs);
                Color barCol = absMs <= _w300
                    ? theme.PrimaryAccent
                    : absMs <= _w100
                        ? theme.SecondaryAccent
                        : (theme.IsLightMode ? new Color(148, 163, 184, 255) : new Color(250, 204, 21, 255));

                Raylib.DrawRectangleRounded(
                    new Rectangle(bx, plotY + plotH - barH, bw, barH),
                    0.35f,
                    4,
                    UiTheme.WithAlpha(barCol, 0.90f * alpha));
            }
        }

        // Mean error caret indicator
        if (_hitErrors.Length > 0)
        {
            float meanNorm = (float)Math.Clamp((_meanErrorMs + _w50) / (2.0 * safeW50), 0.0, 1.0);
            float meanX = plotX + meanNorm * plotW;
            Raylib.DrawTriangle(
                new Vector2(meanX - 5f, plotY - 6f),
                new Vector2(meanX, plotY + 2f),
                new Vector2(meanX + 5f, plotY - 6f),
                UiTheme.WithAlpha(theme.TextPrimary, alpha));
        }

        // Axis labels
        float labelY = plotY + plotH + 6f;
        _fonts.DrawText($"-{(int)Math.Round(_w50)} ms", new Vector2(plotX, labelY), 12, UiTheme.WithAlpha(theme.TextMuted, alpha));
        _fonts.DrawTextCentered("0 ms", new Vector2(centerX, labelY + 7f), 12, UiTheme.WithAlpha(theme.TextMuted, alpha));
        _fonts.DrawTextRight($"+{(int)Math.Round(_w50)} ms", new Vector2(plotX + plotW, labelY), 12, UiTheme.WithAlpha(theme.TextMuted, alpha));
    }

    private static Color GetGradeColor(Grade grade, UiTheme theme)
    {
        if (theme.Id == VisualThemeId.MonochromeDark)
        {
            return grade switch
            {
                Grade.SS or Grade.S => Color.White,
                Grade.A => new Color(226, 232, 240, 255),
                Grade.B => new Color(180, 190, 205, 255),
                Grade.C => new Color(148, 163, 184, 255),
                _ => new Color(120, 130, 145, 255)
            };
        }

        if (theme.Id == VisualThemeId.MonochromeLight)
        {
            return grade switch
            {
                Grade.SS or Grade.S => new Color(17, 19, 24, 255),
                Grade.A => new Color(30, 41, 59, 255),
                Grade.B => new Color(51, 65, 85, 255),
                Grade.C => new Color(71, 85, 105, 255),
                _ => new Color(100, 116, 139, 255)
            };
        }

        return grade switch
        {
            Grade.SS => theme.Id == VisualThemeId.NeonGlass
                ? new Color(0, 229, 255, 255)
                : new Color(250, 204, 21, 255),
            Grade.S => new Color(250, 204, 21, 255),
            Grade.A => new Color(52, 211, 153, 255),
            Grade.B => new Color(56, 189, 248, 255),
            Grade.C => new Color(167, 139, 250, 255),
            _ => new Color(244, 63, 94, 255)
        };
    }

    private static void ComputeLayout(
        int screenW,
        int screenH,
        bool hasReplayButton,
        out Rectangle panel,
        out Rectangle gradeRect,
        out Rectangle statsRect,
        out Rectangle replayBtn,
        out Rectangle retryBtn,
        out Rectangle backBtn)
    {
        float panelW = Math.Min(Math.Max(320f, screenW - 32f), Math.Clamp(screenW * 0.86f, 760f, 1080f));
        float panelH = Math.Min(Math.Max(320f, screenH - 32f), Math.Clamp(screenH * 0.84f, 520f, 650f));
        float panelX = (screenW - panelW) * 0.5f;
        float panelY = (screenH - panelH) * 0.5f;
        panel = new Rectangle(panelX, panelY, panelW, panelH);

        float contentX = panelX + 28f;
        float contentY = panelY + 86f;
        float contentW = panelW - 56f;
        float contentH = panelH - 174f;

        float leftW = contentW * 0.34f;
        float colGap = 20f;
        gradeRect = new Rectangle(contentX, contentY, leftW, contentH);
        statsRect = new Rectangle(contentX + leftW + colGap, contentY, contentW - leftW - colGap, contentH);

        float btnW = hasReplayButton ? 196f : 220f;
        float btnH = 48f;
        float btnY = panelY + panelH - btnH - 22f;
        float gap = 14f;
        backBtn = new Rectangle(panelX + panelW - 28f - btnW, btnY, btnW, btnH);
        retryBtn = new Rectangle(backBtn.X - gap - btnW, btnY, btnW, btnH);
        replayBtn = new Rectangle(retryBtn.X - gap - btnW, btnY, btnW, btnH);
    }
}
