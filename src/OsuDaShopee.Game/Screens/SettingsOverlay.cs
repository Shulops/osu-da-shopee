using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Storage;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Real-time tabbed glass settings overlay accessible via gear button or Ctrl+O
/// from both <see cref="SongSelectScreen"/> and <see cref="PauseOverlay"/>.
/// </summary>
public sealed class SettingsOverlay : IGameScreen
{
    private const int ControlBackgroundDim = 101;
    private const int ControlMouseSensitivity = 102;
    private const int ControlCursorSize = 103;
    private const int ControlMasterVolume = 104;
    private const int ControlMusicVolume = 105;
    private const int ControlSfxVolume = 106;
    private const int ControlAudioOffset = 107;
    private const double BeatIntervalMs = 500.0; // 120 BPM metronome

    private readonly UserSettings _settings;
    private readonly LibraryStore _store;
    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly SliderRenderer _sliders;
    private readonly Action<FpsCapMode> _applyFpsCap;
    private readonly Action<DisplayMode>? _applyDisplayMode;
    private readonly Action _onClose;

    private SettingsTab _activeTab = SettingsTab.Visual;
    private RemapTarget _remapTarget = RemapTarget.None;
    private int _activeDragId;
    private float _scrollOffset;
    private double _openAnimSec;
    private bool _justOpened;
    private bool _settingsDirty;

    private bool _beatTestActive;
    private double _beatTestClockMs;
    private long _lastAudioBeatIndex = -1;
    private float _beatRingFlash01;

    public SettingsOverlay(
        UserSettings settings,
        LibraryStore store,
        ThemeManager themes,
        FontManager fonts,
        AudioEngine audio,
        SliderRenderer sliders,
        Action<FpsCapMode> applyFpsCap,
        Action onClose,
        Action<DisplayMode>? applyDisplayMode = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(sliders);
        ArgumentNullException.ThrowIfNull(applyFpsCap);
        ArgumentNullException.ThrowIfNull(onClose);

        _settings = settings;
        _store = store;
        _themes = themes;
        _fonts = fonts;
        _audio = audio;
        _sliders = sliders;
        _applyFpsCap = applyFpsCap;
        _applyDisplayMode = applyDisplayMode;
        _onClose = onClose;
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _openAnimSec = 0.0;
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        _scrollOffset = 0f;
        _beatTestActive = false;
        _beatTestClockMs = 0.0;
        _lastAudioBeatIndex = -1;
        _beatRingFlash01 = 0f;
        _justOpened = true;
        _settingsDirty = false;
    }

    public void OnExit()
    {
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        _beatTestActive = false;
        if (_settingsDirty)
            SaveSettingsSafe();
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _openAnimSec += safeDt;

        if (_beatRingFlash01 > 0f)
            _beatRingFlash01 = MathF.Max(0f, _beatRingFlash01 - (float)(safeDt * 4.5));

        if (_beatTestActive)
            UpdateMetronomeBeatTest(safeDt);

        if (_justOpened)
        {
            _justOpened = false;
            return;
        }

        if (_remapTarget != RemapTarget.None)
        {
            HandleKeyRemapCapture();
            return;
        }

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);
        if (Raylib.IsKeyPressed(KeyboardKey.Escape) || (ctrl && Raylib.IsKeyPressed(KeyboardKey.O)))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onClose();
            return;
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float anim = (float)Math.Clamp(_openAnimSec / 0.16, 0.0, 1.0);
        float eased = 1f - (1f - anim) * (1f - anim) * (1f - anim);

        Color backdrop = theme.IsLightMode
            ? new Color((byte)235, (byte)240, (byte)248, (byte)(185 * eased))
            : new Color((byte)4, (byte)7, (byte)14, (byte)(188 * eased));
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        ComputeModalRect(screenW, screenH, out Rectangle modal);
        float slideY = (1f - eased) * 18f;
        Rectangle drawModal = new(modal.X, modal.Y + slideY, modal.Width, modal.Height);

        Vector2 mouse = Raylib.GetMousePosition();
        if (!_justOpened &&
            _remapTarget == RemapTarget.None &&
            _activeDragId == 0 &&
            Raylib.IsMouseButtonPressed(MouseButton.Left) &&
            !Raylib.CheckCollisionPointRec(mouse, drawModal))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onClose();
            return;
        }

        UiPrimitives.DrawGlassPanel(drawModal, theme, radius: 18f, highlighted: true, alpha: eased);

        // Header
        float pad = 24f;
        _fonts.DrawText("CONFIGURAÇÕES", new Vector2(drawModal.X + pad, drawModal.Y + 20f), 24, UiTheme.WithAlpha(theme.TextPrimary, eased), bold: true);
        _fonts.DrawText(
            "Alterações aplicadas em tempo real  ·  Ctrl+O ou Esc para fechar",
            new Vector2(drawModal.X + pad, drawModal.Y + 48f),
            13,
            UiTheme.WithAlpha(theme.TextMuted, eased));

        bool headerInteractable = !_justOpened && _activeDragId == 0;
        Rectangle closeBtn = new(drawModal.X + drawModal.Width - pad - 98f, drawModal.Y + 20f, 98f, 38f);
        if (UiPrimitives.DrawButton(closeBtn, "Fechar", _fonts, theme, isPrimary: false, audio: _audio, fontSize: 15, alpha: eased, interactable: headerInteractable))
        {
            _onClose();
            return;
        }

        // Section tabs
        float tabY = drawModal.Y + 78f;
        float tabW = (drawModal.Width - pad * 2f - 20f) / 3f;
        float tabH = 40f;

        if (UiPrimitives.DrawButton(
                new Rectangle(drawModal.X + pad, tabY, tabW, tabH),
                "Visual & Tema",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: _activeTab == SettingsTab.Visual,
                audio: _audio,
                fontSize: 15,
                alpha: eased,
                interactable: headerInteractable))
        {
            SwitchTab(SettingsTab.Visual);
        }

        if (UiPrimitives.DrawButton(
                new Rectangle(drawModal.X + pad + (tabW + 10f), tabY, tabW, tabH),
                "Controles & Mouse",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: _activeTab == SettingsTab.Controls,
                audio: _audio,
                fontSize: 15,
                alpha: eased,
                interactable: headerInteractable))
        {
            SwitchTab(SettingsTab.Controls);
        }

        if (UiPrimitives.DrawButton(
                new Rectangle(drawModal.X + pad + 2f * (tabW + 10f), tabY, tabW, tabH),
                "Áudio & Sincronia",
                _fonts,
                theme,
                isPrimary: false,
                isSelected: _activeTab == SettingsTab.Audio,
                audio: _audio,
                fontSize: 15,
                alpha: eased,
                interactable: headerInteractable))
        {
            SwitchTab(SettingsTab.Audio);
        }

        // Scrollable content viewport
        Rectangle contentViewport = new(
            drawModal.X + pad,
            tabY + tabH + 16f,
            drawModal.Width - pad * 2f,
            MathF.Max(120f, drawModal.Y + drawModal.Height - (tabY + tabH + 34f)));

        float requiredHeight = GetTabContentHeight(_activeTab);
        float maxScroll = MathF.Max(0f, requiredHeight - contentViewport.Height);
        if (Raylib.CheckCollisionPointRec(mouse, contentViewport))
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _scrollOffset = Math.Clamp(_scrollOffset - wheel * 36f, 0f, maxScroll);
        }
        _scrollOffset = Math.Clamp(_scrollOffset, 0f, maxScroll);

        Raylib.BeginScissorMode(
            (int)MathF.Floor(contentViewport.X),
            (int)MathF.Floor(contentViewport.Y),
            Math.Max(1, (int)MathF.Ceiling(contentViewport.Width)),
            Math.Max(1, (int)MathF.Ceiling(contentViewport.Height)));

        float innerW = contentViewport.Width - (maxScroll > 2f ? 12f : 0f);
        float startY = contentViewport.Y - _scrollOffset;
        bool contentInteractable = !_justOpened && Raylib.CheckCollisionPointRec(mouse, contentViewport);

        switch (_activeTab)
        {
            case SettingsTab.Visual:
                RenderVisualTab(contentViewport.X, startY, innerW, theme, eased, contentInteractable);
                break;
            case SettingsTab.Controls:
                RenderControlsTab(contentViewport.X, startY, innerW, theme, eased, contentInteractable);
                break;
            case SettingsTab.Audio:
                RenderAudioTab(contentViewport.X, startY, innerW, theme, eased, contentInteractable);
                break;
        }

        Raylib.EndScissorMode();

        if (_settingsDirty && _activeDragId == 0)
            SaveSettingsSafe();

        if (maxScroll > 2f)
        {
            float trackH = contentViewport.Height - 4f;
            float thumbH = Math.Clamp((contentViewport.Height / requiredHeight) * trackH, 28f, trackH);
            float thumbY = contentViewport.Y + 2f + (_scrollOffset / maxScroll) * (trackH - thumbH);
            float trackX = contentViewport.X + contentViewport.Width - 5f;
            Raylib.DrawRectangleRounded(new Rectangle(trackX, contentViewport.Y + 2f, 4f, trackH), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.35f * eased));
            Raylib.DrawRectangleRounded(new Rectangle(trackX, thumbY, 4f, thumbH), 0.5f, 4, UiTheme.WithAlpha(theme.PrimaryAccent, eased));
        }
    }

    private void RenderVisualTab(float x, float y, float width, UiTheme theme, float alpha, bool interactable)
    {
        bool changed = false;

        // 1. 4 Live Theme Buttons
        _fonts.DrawText("Tema Visual (troca instantânea)", new Vector2(x + 4f, y + 2f), 15, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        y += 28f;

        float gap = 10f;
        float themeBtnW = (width - gap * 3f) / 4f;
        float themeBtnH = 54f;

        (VisualThemeId Id, string Label)[] themes =
        [
            (VisualThemeId.NeonGlass, "Neon Glass"),
            (VisualThemeId.FrutigerAero, "Frutiger Aero"),
            (VisualThemeId.MonochromeDark, "Mono Dark"),
            (VisualThemeId.MonochromeLight, "Mono Light")
        ];

        for (int i = 0; i < themes.Length; i++)
        {
            var item = themes[i];
            ThemeDefinition def = ThemeCatalog.Get(item.Id);
            Color swatch = UiTheme.ToRaylib(def.PrimaryAccent);
            Rectangle btnRect = new(x + i * (themeBtnW + gap), y, themeBtnW, themeBtnH);
            bool selected = _themes.Current.Id == item.Id;

            if (UiPrimitives.DrawButton(
                    btnRect,
                    item.Label,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: selected,
                    accentOverride: swatch,
                    audio: _audio,
                    fontSize: 14,
                    alpha: alpha,
                    interactable: interactable))
            {
                _settings.Theme = item.Id;
                _themes.SetTheme(item.Id);
                _sliders.InvalidateAll();
                changed = true;
            }

            // Color swatch dot indicator
            Raylib.DrawCircleV(new Vector2(btnRect.X + btnRect.Width - 13f, btnRect.Y + 13f), 4.5f, UiTheme.WithAlpha(swatch, alpha));
        }

        y += themeBtnH + 22f;

        // 2. Background Dim slider
        float newDim = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 54f),
            "Escurecimento do Fundo (Background Dim)",
            $"{(int)MathF.Round(_settings.BackgroundDim * 100f)}%",
            _settings.BackgroundDim,
            0.0f,
            1.0f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlBackgroundDim,
            alpha,
            interactable);

        if (MathF.Abs(newDim - _settings.BackgroundDim) > 0.002f)
        {
            _settings.BackgroundDim = newDim;
            changed = true;
        }

        y += 70f;

        // 3. FPS Cap selector
        _fonts.DrawText("Limite de FPS", new Vector2(x + 4f, y), 15, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        y += 26f;

        (FpsCapMode Mode, string Label)[] fpsModes =
        [
            (FpsCapMode.Fps144, "144"),
            (FpsCapMode.Fps240, "240"),
            (FpsCapMode.Fps360, "360"),
            (FpsCapMode.VSync, "VSync"),
            (FpsCapMode.Uncapped, "Sem limite")
        ];

        float fpsBtnW = (width - gap * 4f) / 5f;
        float fpsBtnH = 42f;
        for (int i = 0; i < fpsModes.Length; i++)
        {
            var fps = fpsModes[i];
            Rectangle r = new(x + i * (fpsBtnW + gap), y, fpsBtnW, fpsBtnH);
            if (UiPrimitives.DrawButton(
                    r,
                    fps.Label,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: _settings.FpsCap == fps.Mode,
                    audio: _audio,
                    fontSize: 14,
                    alpha: alpha,
                    interactable: interactable))
            {
                _settings.FpsCap = fps.Mode;
                _applyFpsCap(fps.Mode);
                changed = true;
            }
        }

        y += fpsBtnH + 22f;

        // 4. Display Mode / Resolution selector (Full HD crisp DPI-aware)
        _fonts.DrawText("Resolução e Modo de Tela (F11 alterna Tela Cheia)", new Vector2(x + 4f, y), 15, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        y += 26f;

        (DisplayMode Mode, string Label)[] displayModes =
        [
            (DisplayMode.BorderlessFullscreen, "Tela Cheia Full HD"),
            (DisplayMode.Windowed1080p, "Janela 1920x1080"),
            (DisplayMode.Windowed720p, "Janela 1280x720")
        ];

        float dispBtnW = (width - gap * 2f) / 3f;
        float dispBtnH = 42f;
        for (int i = 0; i < displayModes.Length; i++)
        {
            var dm = displayModes[i];
            Rectangle r = new(x + i * (dispBtnW + gap), y, dispBtnW, dispBtnH);
            if (UiPrimitives.DrawButton(
                    r,
                    dm.Label,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: _settings.DisplayMode == dm.Mode,
                    audio: _audio,
                    fontSize: 14,
                    alpha: alpha,
                    interactable: interactable))
            {
                _settings.DisplayMode = dm.Mode;
                _applyDisplayMode?.Invoke(dm.Mode);
                _sliders.InvalidateAll();
                changed = true;
            }
        }

        y += dispBtnH + 22f;

        // 5. No-Fail toggle
        bool newNoFail = UiPrimitives.DrawToggle(
            new Rectangle(x, y, width, 46f),
            "Modo No-Fail (impede falha por HP zerado)",
            _settings.NoFailEnabled,
            _fonts,
            theme,
            _audio,
            16,
            alpha,
            interactable);

        if (newNoFail != _settings.NoFailEnabled)
        {
            _settings.NoFailEnabled = newNoFail;
            changed = true;
        }

        if (changed)
            _settingsDirty = true;
    }

    private void RenderControlsTab(float x, float y, float width, UiTheme theme, float alpha, bool interactable)
    {
        bool changed = false;

        // Raw Input toggle
        bool newRaw = UiPrimitives.DrawToggle(
            new Rectangle(x, y, width, 44f),
            "Raw Input (Mouse relativo; desligue para Mesa Digitalizadora)",
            _settings.RawInputEnabled,
            _fonts,
            theme,
            _audio,
            15,
            alpha,
            interactable);
        if (newRaw != _settings.RawInputEnabled)
        {
            _settings.RawInputEnabled = newRaw;
            changed = true;
        }
        y += 50f;

        // Mouse Sensitivity slider
        float newSens = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 52f),
            "Sensibilidade do Mouse (Raw Input)",
            $"{_settings.MouseSensitivity:F2}x",
            _settings.MouseSensitivity,
            0.40f,
            3.00f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlMouseSensitivity,
            alpha,
            interactable);
        if (MathF.Abs(newSens - _settings.MouseSensitivity) > 0.002f)
        {
            _settings.MouseSensitivity = newSens;
            changed = true;
        }
        y += 60f;

        // Disable mouse buttons in gameplay
        bool newDisableMouse = UiPrimitives.DrawToggle(
            new Rectangle(x, y, width, 44f),
            "Desativar cliques do mouse no jogo",
            _settings.DisableMouseButtonsInGameplay,
            _fonts,
            theme,
            _audio,
            15,
            alpha,
            interactable);
        if (newDisableMouse != _settings.DisableMouseButtonsInGameplay)
        {
            _settings.DisableMouseButtonsInGameplay = newDisableMouse;
            changed = true;
        }
        y += 50f;

        // Cursor Size slider + live cursor preview
        float sliderW = width - 74f;
        float newCursorSize = UiPrimitives.DrawSlider(
            new Rectangle(x, y, sliderW, 52f),
            "Tamanho do Cursor",
            $"{_settings.CursorSize:F2}x",
            _settings.CursorSize,
            0.50f,
            2.00f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlCursorSize,
            alpha,
            interactable);
        if (MathF.Abs(newCursorSize - _settings.CursorSize) > 0.002f)
        {
            _settings.CursorSize = newCursorSize;
            changed = true;
        }

        // Live cursor size preview badge
        Vector2 previewCenter = new(x + width - 32f, y + 28f);
        float previewR = 11.5f * _settings.CursorSize;
        Raylib.DrawCircleV(previewCenter, MathF.Min(26f, previewR * 0.96f), UiTheme.WithAlpha(theme.PrimaryAccent, 0.92f * alpha));
        Raylib.DrawCircleV(previewCenter, MathF.Min(20f, previewR * 0.72f), UiTheme.WithAlpha(theme.CursorCore, alpha));
        Raylib.DrawCircleV(previewCenter, MathF.Min(9f, previewR * 0.28f), UiTheme.WithAlpha(theme.SecondaryAccent, alpha));

        y += 58f;

        // Cursor Trail toggle
        bool newTrail = UiPrimitives.DrawToggle(
            new Rectangle(x, y, width, 44f),
            "Trilha do Cursor",
            _settings.CursorTrailEnabled,
            _fonts,
            theme,
            _audio,
            15,
            alpha,
            interactable);
        if (newTrail != _settings.CursorTrailEnabled)
        {
            _settings.CursorTrailEnabled = newTrail;
            changed = true;
        }
        y += 54f;

        // Key Remapper (2x2 grid)
        _fonts.DrawText("Remapeador de Teclas (clique e pressione a nova tecla)", new Vector2(x + 4f, y), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        y += 24f;

        float colGap = 12f;
        float rowGap = 10f;
        float keyW = (width - colGap) * 0.5f;
        float keyH = 44f;

        DrawKeybindRow(new Rectangle(x, y, keyW, keyH), "Tecla 1 (Hit)", _settings.Key1, RemapTarget.Key1, theme, alpha, interactable);
        DrawKeybindRow(new Rectangle(x + keyW + colGap, y, keyW, keyH), "Tecla 2 (Hit)", _settings.Key2, RemapTarget.Key2, theme, alpha, interactable);
        DrawKeybindRow(new Rectangle(x, y + keyH + rowGap, keyW, keyH), "Tecla de Pausa", _settings.PauseKey, RemapTarget.PauseKey, theme, alpha, interactable);
        DrawKeybindRow(new Rectangle(x + keyW + colGap, y + keyH + rowGap, keyW, keyH), "Tecla de Retry", _settings.RetryKey, RemapTarget.RetryKey, theme, alpha, interactable);

        if (changed)
            _settingsDirty = true;
    }

    private void RenderAudioTab(float x, float y, float width, UiTheme theme, float alpha, bool interactable)
    {
        bool changed = false;

        float newMaster = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 54f),
            "Volume Master",
            $"{(int)MathF.Round(_settings.MasterVolume * 100f)}%",
            _settings.MasterVolume,
            0.0f,
            1.0f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlMasterVolume,
            alpha,
            interactable);
        if (MathF.Abs(newMaster - _settings.MasterVolume) > 0.002f)
        {
            _settings.MasterVolume = newMaster;
            changed = true;
        }
        y += 64f;

        float newMusic = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 54f),
            "Volume Música",
            $"{(int)MathF.Round(_settings.MusicVolume * 100f)}%",
            _settings.MusicVolume,
            0.0f,
            1.0f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlMusicVolume,
            alpha,
            interactable);
        if (MathF.Abs(newMusic - _settings.MusicVolume) > 0.002f)
        {
            _settings.MusicVolume = newMusic;
            changed = true;
        }
        y += 64f;

        float newSfx = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 54f),
            "Volume Hitsounds (SFX)",
            $"{(int)MathF.Round(_settings.SfxVolume * 100f)}%",
            _settings.SfxVolume,
            0.0f,
            1.0f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlSfxVolume,
            alpha,
            interactable);
        if (MathF.Abs(newSfx - _settings.SfxVolume) > 0.002f)
        {
            _settings.SfxVolume = newSfx;
            changed = true;
        }
        y += 66f;

        int offsetRounded = (int)Math.Round(_settings.GlobalAudioOffsetMs);
        string offsetLabel = offsetRounded > 0 ? $"+{offsetRounded} ms" : $"{offsetRounded} ms";
        float newOffset = UiPrimitives.DrawSlider(
            new Rectangle(x, y, width, 54f),
            "Offset Global de Áudio (-150 ms a +150 ms)",
            offsetLabel,
            (float)_settings.GlobalAudioOffsetMs,
            -150f,
            150f,
            _fonts,
            theme,
            ref _activeDragId,
            ControlAudioOffset,
            alpha,
            interactable);
        if (Math.Abs(newOffset - _settings.GlobalAudioOffsetMs) > 0.25)
        {
            _settings.GlobalAudioOffsetMs = Math.Round(newOffset);
            if (_beatTestActive)
                _lastAudioBeatIndex = (long)Math.Floor((_beatTestClockMs - _settings.GlobalAudioOffsetMs) / BeatIntervalMs);
            changed = true;
        }
        y += 72f;

        if (changed)
        {
            _audio.ApplySettings(_settings);
            _settingsDirty = true;
        }

        // Calibration beat-test card ("Testar Ritmo")
        Rectangle calCard = new(x, y, width, 84f);
        UiPrimitives.DrawGlassPanel(calCard, theme, radius: 12f, highlighted: _beatTestActive, alpha: alpha);

        Rectangle testBtn = new(calCard.X + 16f, calCard.Y + 20f, 186f, 44f);
        if (UiPrimitives.DrawButton(
                testBtn,
                _beatTestActive ? "Parar Metrônomo" : "Testar Ritmo",
                _fonts,
                theme,
                isPrimary: _beatTestActive,
                isSelected: _beatTestActive,
                audio: _audio,
                fontSize: 15,
                alpha: alpha,
                interactable: interactable))
        {
            _beatTestActive = !_beatTestActive;
            _beatTestClockMs = 0.0;
            _lastAudioBeatIndex = -1;
            _beatRingFlash01 = 0f;
        }

        // Visual beat ring & offset readout
        Vector2 ringCenter = new(calCard.X + calCard.Width - 48f, calCard.Y + calCard.Height * 0.5f);
        double phaseMs = ((_beatTestClockMs % BeatIntervalMs) + BeatIntervalMs) % BeatIntervalMs;
        float progress01 = (float)(phaseMs / BeatIntervalMs);
        float approachR = _beatTestActive ? 14f + (1f - progress01) * 18f : 14f;

        Raylib.DrawCircleV(
            ringCenter,
            14f,
            UiTheme.WithAlpha(theme.PrimaryAccent, (_beatTestActive ? 0.22f + 0.45f * _beatRingFlash01 : 0.14f) * alpha));
        Raylib.DrawRing(ringCenter, 12f, 14.5f, 0f, 360f, 32, UiTheme.WithAlpha(theme.PrimaryAccent, alpha));

        if (_beatTestActive)
        {
            Raylib.DrawRing(
                ringCenter,
                approachR - 1.5f,
                approachR + 1.5f,
                0f,
                360f,
                32,
                UiTheme.WithAlpha(theme.SecondaryAccent, (1f - progress01 * 0.45f) * alpha));
        }

        float descX = testBtn.X + testBtn.Width + 16f;
        float descMaxW = MathF.Max(60f, ringCenter.X - 36f - descX);
        string statusLine = _beatTestActive
            ? "Alinhe o som ao flash do anel (120 BPM)"
            : "Clique para calibrar sincronia visual e áudio";
        _fonts.DrawText(
            _fonts.TruncateWithEllipsis(statusLine, 14, descMaxW),
            new Vector2(descX, calCard.Y + 23f),
            14,
            UiTheme.WithAlpha(theme.TextPrimary, alpha));
        _fonts.DrawText(
            _fonts.TruncateWithEllipsis($"Offset atual: {offsetLabel}", 13, descMaxW),
            new Vector2(descX, calCard.Y + 46f),
            13,
            UiTheme.WithAlpha(theme.TextMuted, alpha));
    }

    private void DrawKeybindRow(Rectangle rect, string label, int keyCode, RemapTarget target, UiTheme theme, float alpha, bool interactable)
    {
        bool capturing = _remapTarget == target;
        string keyText = capturing ? "Pressione uma tecla..." : InputManager.GetKeyDisplayName(keyCode);

        UiPrimitives.DrawGlassPanel(rect, theme, radius: 10f, highlighted: capturing, alpha: alpha);

        float btnW = capturing ? 156f : 92f;
        Rectangle keyBtn = new(rect.X + rect.Width - btnW - 8f, rect.Y + 6f, btnW, rect.Height - 12f);

        float labelMaxW = MathF.Max(30f, keyBtn.X - rect.X - 16f);
        string safeLabel = _fonts.TruncateWithEllipsis(label, 14, labelMaxW);
        Vector2 labelSize = _fonts.MeasureText(safeLabel, 14);
        _fonts.DrawText(
            safeLabel,
            new Vector2(rect.X + 12f, rect.Y + (rect.Height - labelSize.Y) * 0.5f),
            14,
            UiTheme.WithAlpha(theme.TextPrimary, alpha));

        if (UiPrimitives.DrawButton(
                keyBtn,
                keyText,
                _fonts,
                theme,
                isPrimary: capturing,
                isSelected: capturing,
                audio: _audio,
                fontSize: capturing ? 12 : 14,
                alpha: alpha,
                interactable: interactable))
        {
            _remapTarget = capturing ? RemapTarget.None : target;
            // Drain any buffered key press from earlier clicks
            while (Raylib.GetKeyPressed() != 0) { }
        }
    }

    private void HandleKeyRemapCapture()
    {
        int key = Raylib.GetKeyPressed();
        if (key <= 0)
            return;

        // Esc cancels remapping when binding another key, or explicitly assigns PauseKey
        if (key == (int)KeyboardKey.Escape && _remapTarget != RemapTarget.PauseKey)
        {
            _remapTarget = RemapTarget.None;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
            return;
        }

        switch (_remapTarget)
        {
            case RemapTarget.Key1:
                _settings.Key1 = key;
                break;
            case RemapTarget.Key2:
                _settings.Key2 = key;
                break;
            case RemapTarget.PauseKey:
                _settings.PauseKey = key;
                break;
            case RemapTarget.RetryKey:
                _settings.RetryKey = key;
                break;
        }

        _remapTarget = RemapTarget.None;
        _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
        _settingsDirty = true;
        SaveSettingsSafe();
    }

    private void UpdateMetronomeBeatTest(double safeDt)
    {
        double prevClock = _beatTestClockMs;
        _beatTestClockMs += safeDt * 1000.0;

        // Visual ring pulses when beatClockMs crosses a BeatIntervalMs boundary
        long prevVisBeat = (long)Math.Floor(prevClock / BeatIntervalMs);
        long currVisBeat = (long)Math.Floor(_beatTestClockMs / BeatIntervalMs);
        if (currVisBeat > prevVisBeat)
            _beatRingFlash01 = 1.0f;

        // Audio click occurs at (CurrentTimeMs = beat * 500 + GlobalAudioOffsetMs) to match SyncClock offset semantics
        double shiftedTime = _beatTestClockMs - _settings.GlobalAudioOffsetMs;
        long audioBeat = (long)Math.Floor(shiftedTime / BeatIntervalMs);
        if (audioBeat > _lastAudioBeatIndex)
        {
            _lastAudioBeatIndex = audioBeat;
            _audio.Mixer.TriggerHitsound(SoundEffectId.HitNormal);
        }
    }

    private void SwitchTab(SettingsTab tab)
    {
        if (_activeTab == tab)
            return;

        _activeTab = tab;
        _scrollOffset = 0f;
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        if (tab != SettingsTab.Audio)
            _beatTestActive = false;
    }

    private void SaveSettingsSafe()
    {
        _settingsDirty = false;
        try
        {
            _store.SaveSettings(_settings);
        }
        catch
        {
            // Avoid interrupting live gameplay/menu if filesystem is temporarily read-only.
        }
    }

    private static float GetTabContentHeight(SettingsTab tab) => tab switch
    {
        SettingsTab.Visual => 440f,
        SettingsTab.Controls => 410f,
        SettingsTab.Audio => 375f,
        _ => 380f
    };

    private static void ComputeModalRect(int screenW, int screenH, out Rectangle modal)
    {
        float modalW = Math.Clamp(screenW * 0.62f, 660f, 880f);
        modalW = Math.Min(modalW, Math.Max(320f, screenW - 32f));
        float modalH = Math.Clamp(screenH * 0.84f, 500f, 680f);
        modalH = Math.Min(modalH, Math.Max(320f, screenH - 32f));
        modal = new Rectangle((screenW - modalW) * 0.5f, (screenH - modalH) * 0.5f, modalW, modalH);
    }

    private enum SettingsTab
    {
        Visual,
        Controls,
        Audio
    }

    private enum RemapTarget
    {
        None,
        Key1,
        Key2,
        PauseKey,
        RetryKey
    }
}
