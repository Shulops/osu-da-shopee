using System.Globalization;
using System.Numerics;
using System.Text;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Skins;
using OsuDaShopee.Core.Storage;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Retractable dark-translucent side settings drawer inspired by osu!lazer's SettingsOverlay.
/// Slides smoothly from the left edge with OutQuint easing, features a live cross-section search bar,
/// organized left icon rail tabs, and reactive sliders persisted in real time to JSON.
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
    private const int ControlPlaybackSpeed = 108;
    private const int ControlParallaxIntensity = 109;
    private const int ControlApproachRate = 110;

    private const double BeatIntervalMs = 500.0; // 120 BPM metronome
    private const float OpenAnimDurationSec = 0.28f;
    private const float CloseAnimDurationSec = 0.20f;
    private const float RailWidth = 70f;

    private readonly UserSettings _settings;
    private readonly LibraryStore _store;
    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly SliderRenderer _sliders;
    private readonly Action<FpsCapMode> _applyFpsCap;
    private readonly Action<DisplayMode>? _applyDisplayMode;
    private readonly OsuSkinManager? _skins;
    private readonly Action<Action<string>>? _openSkinBrowser;
    private readonly Action _onClose;

    private SettingsTab _activeTab = SettingsTab.Visual;
    private RemapTarget _remapTarget = RemapTarget.None;
    private int _activeDragId;
    private float _scrollOffset;
    private float _targetScrollOffset;
    private float _lastContentHeight = 600f;

    private float _slideProgress01;
    private bool _isClosing;
    private bool _justOpened;
    private bool _settingsDirty;
    private bool _pendingImportSkinDialog;
    private double _animTimeSec;

    private string _searchQuery = string.Empty;
    private bool _searchFocused;

    private string _skinStatusMsg = string.Empty;
    private float _skinStatusTimerSec;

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
        Action<DisplayMode>? applyDisplayMode = null,
        OsuSkinManager? skins = null,
        Action<Action<string>>? openSkinBrowser = null)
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
        _skins = skins;
        _openSkinBrowser = openSkinBrowser;
        _onClose = onClose;
    }

    public string SearchQuery => _searchQuery;

    public void SetSearchQuery(string query)
    {
        _searchQuery = query?.Trim() ?? string.Empty;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
    }

    /// <summary>
    /// Case- and accent-insensitive substring matcher used by the live settings search bar.
    /// </summary>
    public static bool MatchesSearch(string? query, string title, string keywords)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        string normQuery = NormalizeSearchText(query);
        if (normQuery.Length == 0)
            return true;

        string haystack = NormalizeSearchText($"{title} {keywords}");
        string[] tokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!haystack.Contains(tokens[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _slideProgress01 = 0f;
        _isClosing = false;
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
        _searchQuery = string.Empty;
        _searchFocused = false;
        _beatTestActive = false;
        _beatTestClockMs = 0.0;
        _lastAudioBeatIndex = -1;
        _beatRingFlash01 = 0f;
        _justOpened = true;
        _settingsDirty = false;
        _pendingImportSkinDialog = false;
        _skins?.RefreshInstalledSkins();
    }

    public void OnExit()
    {
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        _beatTestActive = false;
        _searchFocused = false;
        if (_settingsDirty)
            SaveSettingsSafe();
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        float dt = (float)safeDt;
        _animTimeSec += safeDt;

        if (_isClosing)
        {
            _slideProgress01 = MathF.Max(0f, _slideProgress01 - dt / CloseAnimDurationSec);
            if (_slideProgress01 <= 0.001f)
            {
                _isClosing = false;
                _onClose();
            }
            return;
        }

        _slideProgress01 = MathF.Min(1f, _slideProgress01 + dt / OpenAnimDurationSec);
        _scrollOffset = UiMotion.Damp(_scrollOffset, _targetScrollOffset, 0.045f, dt);

        if (_skinStatusTimerSec > 0f)
            _skinStatusTimerSec = MathF.Max(0f, _skinStatusTimerSec - dt);

        if (_pendingImportSkinDialog)
        {
            _pendingImportSkinDialog = false;
            RunImportSkinDialog();
        }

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
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.F))
        {
            _searchFocused = true;
            return;
        }

        if (_searchFocused)
        {
            HandleSearchTyping();
            if (Raylib.IsKeyPressed(KeyboardKey.Escape))
            {
                if (_searchQuery.Length > 0)
                {
                    _searchQuery = string.Empty;
                    _scrollOffset = 0f;
                    _targetScrollOffset = 0f;
                }
                else
                {
                    _searchFocused = false;
                }
                return;
            }

            if (Raylib.IsKeyPressed(KeyboardKey.Enter))
            {
                _searchFocused = false;
                return;
            }
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.Escape) || (ctrl && Raylib.IsKeyPressed(KeyboardKey.O)))
        {
            BeginClose();
            return;
        }
        else if (ctrl && Raylib.IsKeyPressed(KeyboardKey.O))
        {
            BeginClose();
            return;
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float eased = _isClosing
            ? 1f - UiMotion.OutQuint(1f - _slideProgress01)
            : UiMotion.OutQuint(_slideProgress01);

        // Subtle translucent backdrop dim so the live parallax background remains visible!
        Color backdrop = theme.IsLightMode
            ? new Color((byte)230, (byte)236, (byte)245, (byte)(145 * eased))
            : new Color((byte)12, (byte)9, (byte)16, (byte)(155 * eased));
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        float drawerW = Math.Clamp(screenW * 0.36f, 520f, 680f);
        drawerW = Math.Min(drawerW, Math.Max(360f, screenW - 24f));
        float drawerX = -drawerW * (1f - eased);
        Rectangle drawerRect = new(drawerX, 0f, drawerW, screenH);

        Vector2 mouse = Raylib.GetMousePosition();
        bool interactableBase = !_justOpened && !_isClosing && _slideProgress01 > 0.75f;

        if (interactableBase &&
            _remapTarget == RemapTarget.None &&
            _activeDragId == 0 &&
            Raylib.IsMouseButtonPressed(MouseButton.Left) &&
            !Raylib.CheckCollisionPointRec(mouse, drawerRect))
        {
            BeginClose();
            return;
        }

        // Drawer drop shadow along right edge
        Raylib.DrawRectangleGradientH(
            (int)MathF.Round(drawerRect.X + drawerRect.Width),
            0,
            26,
            screenH,
            new Color((byte)0, (byte)0, (byte)0, (byte)(115 * eased)),
            new Color((byte)0, (byte)0, (byte)0, (byte)0));

        // Dark translucent main drawer body (#1C171E / #221A26 in osu!lazer theme)
        Color bodyFill = theme.IsLightMode
            ? new Color((byte)246, (byte)248, (byte)252, (byte)(244 * eased))
            : new Color(theme.BackgroundBase.R, theme.BackgroundBase.G, theme.BackgroundBase.B, (byte)(238 * eased));
        Raylib.DrawRectangleRec(drawerRect, bodyFill);

        // Left category icon rail
        Rectangle railRect = new(drawerRect.X, 0f, RailWidth, screenH);
        Color railFill = theme.IsLightMode
            ? UiTheme.LerpColor(theme.BackgroundBase, theme.PanelBorder, 0.16f)
            : UiTheme.LerpColor(theme.BackgroundBase, Color.Black, 0.28f);
        Raylib.DrawRectangleRec(railRect, UiTheme.WithAlpha(railFill, 0.96f * eased));

        // Right glowing osu!lazer edge border
        Raylib.DrawLineEx(
            new Vector2(drawerRect.X + drawerRect.Width - 1f, 0f),
            new Vector2(drawerRect.X + drawerRect.Width - 1f, screenH),
            2.0f,
            UiTheme.WithAlpha(theme.PrimaryAccent, 0.78f * eased));

        // Subtle divider between icon rail and content pane
        Raylib.DrawLineEx(
            new Vector2(railRect.X + railRect.Width, 0f),
            new Vector2(railRect.X + railRect.Width, screenH),
            1.0f,
            UiTheme.WithAlpha(theme.PanelBorder, 0.45f * eased));

        bool headerInteractable = interactableBase && _activeDragId == 0;
        RenderLeftCategoryRail(railRect, theme, eased, headerInteractable);

        // Main right content column inside drawer
        float colX = railRect.X + railRect.Width + 22f;
        float colW = drawerRect.Width - RailWidth - 44f;

        // Drawer Header
        _fonts.DrawText("CONFIGURAÇÕES", new Vector2(colX, 22f), 25, UiTheme.WithAlpha(theme.TextPrimary, eased), bold: true);
        _fonts.DrawText(
            "Atualização em tempo real  ·  Salvo automaticamente em JSON",
            new Vector2(colX, 52f),
            12,
            UiTheme.WithAlpha(theme.TextMuted, eased));

        // Close button (slanted pill)
        Rectangle closeBtn = new(colX + colW - 88f, 22f, 88f, 34f);
        if (UiPrimitives.DrawSlantedButton(
                closeBtn,
                "FECHAR",
                null,
                _fonts,
                theme,
                skewPx: 9f,
                isPrimary: false,
                accentOverride: theme.PrimaryAccent,
                audio: _audio,
                fontSize: 12,
                alpha: eased,
                interactable: headerInteractable))
        {
            BeginClose();
            return;
        }

        // Live Search Bar
        Rectangle searchRect = new(colX, 78f, colW, 42f);
        RenderSearchBar(searchRect, theme, eased, headerInteractable, mouse);

        // Active Section Pill Header (or Search Filter indicator)
        float headerInfoY = 132f;
        bool isSearching = !string.IsNullOrWhiteSpace(_searchQuery);
        string sectionTitle = isSearching
            ? $"RESULTADOS PARA \"{_searchQuery.ToUpperInvariant()}\""
            : GetTabTitle(_activeTab);
        Color sectionCol = isSearching ? new Color(0xFF, 0xCC, 0x22, 255) : theme.PrimaryAccent;
        _fonts.DrawText(sectionTitle, new Vector2(colX + 2f, headerInfoY), 13, UiTheme.WithAlpha(sectionCol, eased), bold: true);

        Raylib.DrawLineEx(
            new Vector2(colX, headerInfoY + 22f),
            new Vector2(colX + colW, headerInfoY + 22f),
            1.2f,
            UiTheme.WithAlpha(sectionCol, 0.40f * eased));

        // Scrollable Settings Viewport
        Rectangle contentViewport = new(
            colX,
            headerInfoY + 30f,
            colW,
            MathF.Max(140f, screenH - (headerInfoY + 46f)));

        float maxScroll = MathF.Max(0f, _lastContentHeight - contentViewport.Height);
        if (interactableBase && Raylib.CheckCollisionPointRec(mouse, contentViewport))
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _targetScrollOffset = Math.Clamp(_targetScrollOffset - wheel * 46f, 0f, maxScroll);
        }
        _targetScrollOffset = Math.Clamp(_targetScrollOffset, 0f, maxScroll);
        _scrollOffset = Math.Clamp(_scrollOffset, 0f, maxScroll);

        Raylib.BeginScissorMode(
            (int)MathF.Floor(contentViewport.X - 4f),
            (int)MathF.Floor(contentViewport.Y),
            Math.Max(1, (int)MathF.Ceiling(contentViewport.Width + 8f)),
            Math.Max(1, (int)MathF.Ceiling(contentViewport.Height)));

        float innerW = contentViewport.Width - (maxScroll > 2f ? 12f : 0f);
        float startY = contentViewport.Y - _scrollOffset;
        float cursorY = startY;
        bool contentInteractable = interactableBase && Raylib.CheckCollisionPointRec(mouse, contentViewport);

        int renderedItems = RenderFilteredSettings(contentViewport.X, ref cursorY, innerW, theme, eased, contentInteractable, isSearching);
        _lastContentHeight = MathF.Max(80f, cursorY - startY + 18f);

        if (renderedItems == 0)
        {
            _fonts.DrawTextCentered(
                "Nenhuma configuração encontrada",
                new Vector2(contentViewport.X + innerW * 0.5f, contentViewport.Y + 90f),
                17,
                UiTheme.WithAlpha(theme.TextPrimary, eased),
                bold: true);
            _fonts.DrawTextCentered(
                "Tente buscar por: paralaxe, ar, volume, offset, skin, mouse ou velocidade",
                new Vector2(contentViewport.X + innerW * 0.5f, contentViewport.Y + 118f),
                13,
                UiTheme.WithAlpha(theme.TextMuted, eased));
        }

        Raylib.EndScissorMode();

        if (_settingsDirty && _activeDragId == 0)
            SaveSettingsSafe();

        // Scrollbar
        if (maxScroll > 2f)
        {
            float trackH = contentViewport.Height - 4f;
            float thumbH = Math.Clamp((contentViewport.Height / _lastContentHeight) * trackH, 32f, trackH);
            float thumbY = contentViewport.Y + 2f + (_scrollOffset / maxScroll) * (trackH - thumbH);
            float trackX = contentViewport.X + contentViewport.Width - 5f;
            Raylib.DrawRectangleRounded(new Rectangle(trackX, contentViewport.Y + 2f, 4f, trackH), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.30f * eased));
            Raylib.DrawRectangleRounded(new Rectangle(trackX, thumbY, 4f, thumbH), 0.5f, 4, UiTheme.WithAlpha(theme.PrimaryAccent, eased));
        }
    }

    private void RenderLeftCategoryRail(Rectangle rail, UiTheme theme, float alpha, bool interactable)
    {
        // Mini osu! emblem at top of rail
        Vector2 logoCenter = new(rail.X + rail.Width * 0.5f, 44f);
        Raylib.DrawCircleV(logoCenter, 19f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.24f * alpha));
        Raylib.DrawRing(logoCenter, 15.5f, 19f, 0f, 360f, 32, UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
        _fonts.DrawTextCentered("osu!", logoCenter, 12, UiTheme.WithAlpha(Color.White, alpha), bold: true);

        SettingsTab[] tabs = [SettingsTab.Visual, SettingsTab.Gameplay, SettingsTab.Controls, SettingsTab.Audio];
        string[] shortLabels = ["VISUAL", "JOGO", "MOUSE", "ÁUDIO"];
        Vector2 mouse = Raylib.GetMousePosition();
        float startY = 96f;
        float btnH = 68f;
        float gap = 10f;

        for (int i = 0; i < tabs.Length; i++)
        {
            SettingsTab tab = tabs[i];
            Rectangle btnRect = new(rail.X + 4f, startY + i * (btnH + gap), rail.Width - 8f, btnH);
            bool selected = string.IsNullOrWhiteSpace(_searchQuery) && _activeTab == tab;
            bool hovered = interactable && Raylib.CheckCollisionPointRec(mouse, btnRect);

            if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
                _searchQuery = string.Empty;
                _searchFocused = false;
                SwitchTab(tab);
            }

            Color tabAccent = tab switch
            {
                SettingsTab.Visual => theme.PrimaryAccent,
                SettingsTab.Gameplay => new Color(0xFF, 0xCC, 0x22, 255),
                SettingsTab.Controls => theme.SecondaryAccent,
                _ => theme.PrimaryAccent
            };

            if (selected || hovered)
            {
                Raylib.DrawRectangleRounded(
                    btnRect,
                    0.26f,
                    8,
                    UiTheme.WithAlpha(tabAccent, (selected ? 0.22f : 0.12f) * alpha));
            }

            if (selected)
            {
                Raylib.DrawRectangleRounded(
                    new Rectangle(rail.X, btnRect.Y + 10f, 4.5f, btnRect.Height - 20f),
                    0.5f,
                    4,
                    UiTheme.WithAlpha(tabAccent, alpha));
            }

            Vector2 iconCenter = new(btnRect.X + btnRect.Width * 0.5f, btnRect.Y + 24f);
            Color iconCol = UiTheme.WithAlpha(selected || hovered ? tabAccent : theme.TextMuted, alpha);
            DrawTabVectorIcon(tab, iconCenter, iconCol);

            _fonts.DrawTextCentered(
                shortLabels[i],
                new Vector2(btnRect.X + btnRect.Width * 0.5f, btnRect.Y + 50f),
                10,
                UiTheme.WithAlpha(selected ? theme.TextPrimary : theme.TextMuted, alpha),
                bold: selected);
        }
    }

    private void RenderSearchBar(Rectangle rect, UiTheme theme, float alpha, bool interactable, Vector2 mouse)
    {
        bool hovered = interactable && Raylib.CheckCollisionPointRec(mouse, rect);
        if (interactable && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            Rectangle clearRect = new(rect.X + rect.Width - 34f, rect.Y + 6f, 28f, rect.Height - 12f);
            if (_searchQuery.Length > 0 && Raylib.CheckCollisionPointRec(mouse, clearRect))
            {
                _searchQuery = string.Empty;
                _scrollOffset = 0f;
                _targetScrollOffset = 0f;
                _searchFocused = true;
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            }
            else
            {
                _searchFocused = hovered;
            }
        }

        float round = UiPrimitives.ComputeRoundness(rect, 11f);
        Color fill = theme.IsLightMode
            ? UiTheme.LerpColor(theme.PanelFill, Color.White, 0.45f)
            : UiTheme.LerpColor(theme.PanelFill, Color.Black, 0.20f);
        Raylib.DrawRectangleRounded(rect, round, 8, UiTheme.WithAlpha(fill, alpha));
        Raylib.DrawRectangleRoundedLinesEx(
            rect,
            round,
            8,
            _searchFocused ? 1.8f : 1.1f,
            UiTheme.WithAlpha(_searchFocused ? theme.PrimaryAccent : theme.PanelBorder, alpha));

        // Magnifying glass vector icon
        Vector2 magCenter = new(rect.X + 19f, rect.Y + rect.Height * 0.5f - 1f);
        Color magCol = UiTheme.WithAlpha(_searchFocused ? theme.PrimaryAccent : theme.TextMuted, alpha);
        Raylib.DrawCircleLines((int)magCenter.X, (int)magCenter.Y, 5.5f, magCol);
        Raylib.DrawLineEx(magCenter + new Vector2(4f, 4f), magCenter + new Vector2(8.5f, 8.5f), 1.8f, magCol);

        bool hasQuery = _searchQuery.Length > 0;
        string display = hasQuery
            ? _fonts.TruncateWithEllipsis(_searchQuery, 15, rect.Width - 72f)
            : "Buscar configuração (paralaxe, AR, volume, offset, skin...)";
        Vector2 sz = _fonts.MeasureText(display, 15);
        float textY = rect.Y + (rect.Height - sz.Y) * 0.5f;
        _fonts.DrawText(display, new Vector2(rect.X + 36f, textY), 15, UiTheme.WithAlpha(hasQuery ? theme.TextPrimary : theme.TextMuted, alpha));

        if (_searchFocused && ((int)(_animTimeSec * 2.0) % 2 == 0))
        {
            float caretX = rect.X + 36f + (hasQuery ? sz.X + 2f : 0f);
            Raylib.DrawLineEx(
                new Vector2(caretX, rect.Y + 9f),
                new Vector2(caretX, rect.Y + rect.Height - 9f),
                1.8f,
                UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
        }

        if (hasQuery)
        {
            _fonts.DrawTextCentered(
                "×",
                new Vector2(rect.X + rect.Width - 18f, rect.Y + rect.Height * 0.5f),
                18,
                UiTheme.WithAlpha(theme.PrimaryAccent, alpha),
                bold: true);
        }
    }

    private int RenderFilteredSettings(
        float x,
        ref float y,
        float width,
        UiTheme theme,
        float alpha,
        bool interactable,
        bool isSearching)
    {
        int count = 0;
        bool changed = false;
        bool audioChanged = false;

        bool Show(SettingsTab tab, string title, string keywords)
        {
            if (isSearching)
                return MatchesSearch(_searchQuery, title, keywords);
            return _activeTab == tab;
        }

        // ==================== VISUAL & PARALAXE ====================
        if (Show(SettingsTab.Visual, "Intensidade do Paralaxe", "parallax paralaxe fundo movimento cursor profundidade menu visual"))
        {
            count++;
            float newParallax = UiPrimitives.DrawSlider(
                new Rectangle(x, y, width, 54f),
                "Intensidade do Paralaxe",
                _settings.ParallaxIntensity <= 0.01f ? "Desligado" : $"{(int)MathF.Round(_settings.ParallaxIntensity * 100f)}%",
                _settings.ParallaxIntensity,
                0.0f,
                2.0f,
                _fonts,
                theme,
                ref _activeDragId,
                ControlParallaxIntensity,
                alpha,
                interactable);
            if (MathF.Abs(newParallax - _settings.ParallaxIntensity) > 0.002f)
            {
                _settings.ParallaxIntensity = newParallax;
                changed = true;
            }
            y += 64f;
        }

        if (Show(SettingsTab.Visual, "Tema Visual", "tema theme lazer neon frutiger aero mono dark light cores visual"))
        {
            count++;
            _fonts.DrawText("Tema Visual (troca instantânea)", new Vector2(x + 4f, y + 2f), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 24f;

            float gap = 8f;
            float themeBtnW = (width - gap) * 0.5f;
            float themeBtnH = 44f;

            (VisualThemeId Id, string Label)[] themes =
            [
                (VisualThemeId.NeonGlass, "osu! Lazer"),
                (VisualThemeId.FrutigerAero, "Frutiger Aero"),
                (VisualThemeId.MonochromeDark, "Mono Dark"),
                (VisualThemeId.MonochromeLight, "Mono Light")
            ];

            for (int i = 0; i < themes.Length; i++)
            {
                int col = i % 2;
                int row = i / 2;
                var item = themes[i];
                ThemeDefinition def = ThemeCatalog.Get(item.Id);
                Color swatch = UiTheme.ToRaylib(def.PrimaryAccent);
                Rectangle btnRect = new(x + col * (themeBtnW + gap), y + row * (themeBtnH + gap), themeBtnW, themeBtnH);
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

                Raylib.DrawCircleV(new Vector2(btnRect.X + btnRect.Width - 14f, btnRect.Y + 14f), 4.5f, UiTheme.WithAlpha(swatch, alpha));
            }
            y += (themeBtnH + gap) * 2f + 12f;
        }

        if (Show(SettingsTab.Visual, "Escurecimento do Fundo", "background dim escurecimento brilho opacidade fundo visual"))
        {
            count++;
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
            y += 64f;
        }

        if (Show(SettingsTab.Visual, "Limite de FPS", "fps vsync 144 240 360 taxa quadros desempenho visual"))
        {
            count++;
            _fonts.DrawText("Limite de FPS", new Vector2(x + 4f, y), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 24f;

            (FpsCapMode Mode, string Label)[] fpsModes =
            [
                (FpsCapMode.Fps144, "144"),
                (FpsCapMode.Fps240, "240"),
                (FpsCapMode.Fps360, "360"),
                (FpsCapMode.VSync, "VSync"),
                (FpsCapMode.Uncapped, "Livre")
            ];

            float gap = 8f;
            float fpsBtnW = (width - gap * 4f) / 5f;
            float fpsBtnH = 38f;
            for (int i = 0; i < fpsModes.Length; i++)
            {
                var fps = fpsModes[i];
                Rectangle r = new(x + i * (fpsBtnW + gap), y, fpsBtnW, fpsBtnH);
                if (UiPrimitives.DrawButton(
                        r,
                        fps.Label,
                        _fonts,
                        theme,
                        isSelected: _settings.FpsCap == fps.Mode,
                        audio: _audio,
                        fontSize: 13,
                        alpha: alpha,
                        interactable: interactable))
                {
                    _settings.FpsCap = fps.Mode;
                    _applyFpsCap(fps.Mode);
                    changed = true;
                }
            }
            y += fpsBtnH + 18f;
        }

        if (Show(SettingsTab.Visual, "Resolução e Modo de Tela", "resolucao tela cheia fullscreen janela 1080p 720p f11 visual"))
        {
            count++;
            _fonts.DrawText("Resolução e Modo de Tela (F11 alterna)", new Vector2(x + 4f, y), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 24f;

            (DisplayMode Mode, string Label)[] displayModes =
            [
                (DisplayMode.BorderlessFullscreen, "Tela Cheia"),
                (DisplayMode.Windowed1080p, "1920x1080"),
                (DisplayMode.Windowed720p, "1280x720")
            ];

            float gap = 8f;
            float dispBtnW = (width - gap * 2f) / 3f;
            float dispBtnH = 38f;
            for (int i = 0; i < displayModes.Length; i++)
            {
                var dm = displayModes[i];
                Rectangle r = new(x + i * (dispBtnW + gap), y, dispBtnW, dispBtnH);
                if (UiPrimitives.DrawButton(
                        r,
                        dm.Label,
                        _fonts,
                        theme,
                        isSelected: _settings.DisplayMode == dm.Mode,
                        audio: _audio,
                        fontSize: 13,
                        alpha: alpha,
                        interactable: interactable))
                {
                    _settings.DisplayMode = dm.Mode;
                    _applyDisplayMode?.Invoke(dm.Mode);
                    _sliders.InvalidateAll();
                    changed = true;
                }
            }
            y += dispBtnH + 18f;
        }

        if (_skins is not null && Show(SettingsTab.Visual, "Skin do osu!", "skin osk importar textura sprites hitsounds visual"))
        {
            count++;
            _fonts.DrawText("Skin do osu! (.osk ou pasta com skin.ini)", new Vector2(x + 4f, y), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 24f;

            float gap = 8f;
            float arrowW = 38f;
            float importW = 132f;
            float nameBoxW = MathF.Max(100f, width - arrowW * 2f - importW - gap * 3f);
            float skinRowH = 40f;

            IReadOnlyList<InstalledSkinInfo> installed = _skins.InstalledSkins;
            int totalChoices = installed.Count + 1;
            int currentIdx = 0;
            if (!string.IsNullOrWhiteSpace(_settings.ActiveSkinId))
            {
                for (int s = 0; s < installed.Count; s++)
                {
                    if (string.Equals(installed[s].SkinId, _settings.ActiveSkinId, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIdx = s + 1;
                        break;
                    }
                }
            }

            if (UiPrimitives.DrawButton(new Rectangle(x, y, arrowW, skinRowH), "<", _fonts, theme, audio: _audio, fontSize: 15, alpha: alpha, enabled: totalChoices > 1, interactable: interactable))
            {
                int prevIdx = (currentIdx - 1 + totalChoices) % totalChoices;
                string newId = prevIdx == 0 ? string.Empty : installed[prevIdx - 1].SkinId;
                _settings.ActiveSkinId = newId;
                _skins.ActivateSkin(newId);
                changed = true;
            }

            Rectangle nameRect = new(x + arrowW + gap, y, nameBoxW, skinRowH);
            float nameRound = UiPrimitives.ComputeRoundness(nameRect, 10f);
            Raylib.DrawRectangleRounded(nameRect, nameRound, 8, UiTheme.WithAlpha(theme.PanelFill, alpha));
            Raylib.DrawRectangleRoundedLinesEx(nameRect, nameRound, 8, 1.2f, UiTheme.WithAlpha(_skins.HasActiveCustomSkin ? theme.PrimaryAccent : theme.PanelBorder, alpha));

            string skinLabel = _fonts.TruncateWithEllipsis(_skins.ActiveDisplayName, 14, nameRect.Width - 16f, bold: true);
            _fonts.DrawTextCentered(skinLabel, new Vector2(nameRect.X + nameRect.Width * 0.5f, nameRect.Y + nameRect.Height * 0.5f), 14, UiTheme.WithAlpha(theme.TextPrimary, alpha), bold: true);

            if (UiPrimitives.DrawButton(new Rectangle(nameRect.X + nameRect.Width + gap, y, arrowW, skinRowH), ">", _fonts, theme, audio: _audio, fontSize: 15, alpha: alpha, enabled: totalChoices > 1, interactable: interactable))
            {
                int nextIdx = (currentIdx + 1) % totalChoices;
                string newId = nextIdx == 0 ? string.Empty : installed[nextIdx - 1].SkinId;
                _settings.ActiveSkinId = newId;
                _skins.ActivateSkin(newId);
                changed = true;
            }

            if (UiPrimitives.DrawButton(new Rectangle(x + width - importW, y, importW, skinRowH), "+ Importar .osk", _fonts, theme, accentOverride: theme.SecondaryAccent, audio: _audio, fontSize: 13, alpha: alpha, interactable: interactable))
            {
                _pendingImportSkinDialog = true;
            }

            y += skinRowH + 8f;
            if (_skinStatusTimerSec > 0f && !string.IsNullOrWhiteSpace(_skinStatusMsg))
            {
                _fonts.DrawText(_fonts.TruncateWithEllipsis(_skinStatusMsg, 12, width - 8f), new Vector2(x + 4f, y), 12, UiTheme.WithAlpha(theme.PrimaryAccent, alpha), bold: true);
                y += 22f;
            }
            else
            {
                y += 8f;
            }
        }

        // ==================== GAMEPLAY & AR ====================
        if (Show(SettingsTab.Gameplay, "Approach Rate (AR)", "approach rate ar velocidade circulo aproximacao override gameplay jogo"))
        {
            count++;
            bool isAutoAr = _settings.ApproachRateOverride <= 0.05f;
            float sliderVal = isAutoAr ? 3.8f : _settings.ApproachRateOverride;
            string arText = isAutoAr ? "Auto (Mapa)" : $"AR {_settings.ApproachRateOverride:F1}";

            float autoBtnW = 76f;
            float sliderW = width - autoBtnW - 10f;

            float rawAr = UiPrimitives.DrawSlider(
                new Rectangle(x, y, sliderW, 54f),
                "Approach Rate (AR)",
                arText,
                sliderVal,
                3.8f,
                10.0f,
                _fonts,
                theme,
                ref _activeDragId,
                ControlApproachRate,
                alpha,
                interactable);

            if (MathF.Abs(rawAr - sliderVal) > 0.01f)
            {
                if (rawAr < 3.95f)
                {
                    _settings.ApproachRateOverride = 0.0f;
                }
                else
                {
                    float snapped = MathF.Round(rawAr * 10f) / 10f;
                    _settings.ApproachRateOverride = Math.Clamp(snapped, 4.0f, 10.0f);
                }
                changed = true;
            }

            if (UiPrimitives.DrawButton(
                    new Rectangle(x + sliderW + 10f, y + 12f, autoBtnW, 36f),
                    "Auto",
                    _fonts,
                    theme,
                    isSelected: isAutoAr,
                    accentOverride: new Color(0xFF, 0xCC, 0x22, 255),
                    audio: _audio,
                    fontSize: 13,
                    alpha: alpha,
                    interactable: interactable))
            {
                _settings.ApproachRateOverride = 0.0f;
                changed = true;
            }

            y += 58f;
            string arHint = isAutoAr
                ? "Usando o AR nativo de cada dificuldade. Arraste o slider para forçar AR 4.0–10.0."
                : $"Forçando AR {_settings.ApproachRateOverride:F1} em todas as partidas (aplicado ao vivo!).";
            _fonts.DrawText(_fonts.TruncateWithEllipsis(arHint, 12, width - 8f), new Vector2(x + 4f, y), 12, UiTheme.WithAlpha(theme.TextMuted, alpha));
            y += 26f;
        }

        if (Show(SettingsTab.Gameplay, "Velocidade da Música", "velocidade speed rate double time dt 4x acelerar gameplay jogo"))
        {
            count++;
            float rawSpeed = UiPrimitives.DrawSlider(
                new Rectangle(x, y, width, 54f),
                "Velocidade da Música (0.50x a 4.00x · tom preservado)",
                $"{_settings.PlaybackSpeed:F2}x",
                _settings.PlaybackSpeed,
                0.50f,
                4.00f,
                _fonts,
                theme,
                ref _activeDragId,
                ControlPlaybackSpeed,
                alpha,
                interactable);
            float snappedSpeed = MathF.Round(rawSpeed * 20f) / 20f;
            if (MathF.Abs(snappedSpeed - _settings.PlaybackSpeed) > 0.005f)
            {
                _settings.PlaybackSpeed = snappedSpeed;
                changed = true;
                audioChanged = true;
            }
            y += 66f;
        }

        if (Show(SettingsTab.Gameplay, "Mods Clássicos (osu!standard)", "mods hd hr ez fl rx ap hidden hardrock easy flashlight relax autopilot gameplay jogo"))
        {
            count++;
            _fonts.DrawText("Mods Clássicos (osu!standard)", new Vector2(x + 4f, y + 2f), 14, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 24f;

            (GameplayMods Mod, string Label, Color Accent)[] mods =
            [
                (GameplayMods.Hidden, "HD · Hidden", new Color(0xFF, 0xCC, 0x22, 255)),
                (GameplayMods.HardRock, "HR · HardRock", new Color(244, 63, 94, 255)),
                (GameplayMods.Easy, "EZ · Easy (3 vidas)", theme.EasyColor),
                (GameplayMods.Flashlight, "FL · Flashlight", new Color(192, 132, 252, 255)),
                (GameplayMods.Relax, "RX · Relax", theme.SecondaryAccent),
                (GameplayMods.Autopilot, "AP · Autopilot", theme.PrimaryAccent)
            ];

            float mGap = 8f;
            float mW = (width - mGap) * 0.5f;
            float mH = 38f;
            for (int i = 0; i < mods.Length; i++)
            {
                int col = i % 2;
                int row = i / 2;
                var m = mods[i];
                bool isOn = (_settings.ActiveMods & m.Mod) != 0;
                Rectangle mRect = new(x + col * (mW + mGap), y + row * (mH + mGap), mW, mH);
                if (UiPrimitives.DrawButton(
                        mRect,
                        m.Label,
                        _fonts,
                        theme,
                        isSelected: isOn,
                        accentOverride: m.Accent,
                        audio: _audio,
                        fontSize: 13,
                        alpha: alpha,
                        interactable: interactable))
                {
                    _settings.ActiveMods = ModHelper.Toggle(_settings.ActiveMods, m.Mod);
                    changed = true;
                }
            }

            y += (mH + mGap) * 3f + 10f;
        }

        if (Show(SettingsTab.Gameplay, "Modo Autoplay", "auto autoplay bot assistir demonstracao gameplay jogo"))
        {
            count++;
            bool newAuto = UiPrimitives.DrawToggle(
                new Rectangle(x, y, width, 44f),
                "Modo Autoplay (bot joga automaticamente)",
                _settings.AutoplayEnabled,
                _fonts,
                theme,
                _audio,
                15,
                alpha,
                interactable);
            if (newAuto != _settings.AutoplayEnabled)
            {
                _settings.AutoplayEnabled = newAuto;
                changed = true;
            }
            y += 52f;
        }

        if (Show(SettingsTab.Gameplay, "Modo No-Fail", "no fail nofail vida hp morrer falha gameplay jogo"))
        {
            count++;
            bool newNoFail = UiPrimitives.DrawToggle(
                new Rectangle(x, y, width, 44f),
                "Modo No-Fail (impede falha por HP zerado)",
                _settings.NoFailEnabled,
                _fonts,
                theme,
                _audio,
                15,
                alpha,
                interactable);
            if (newNoFail != _settings.NoFailEnabled)
            {
                _settings.NoFailEnabled = newNoFail;
                changed = true;
            }
            y += 54f;
        }

        // ==================== CONTROLES & MOUSE ====================
        if (Show(SettingsTab.Controls, "Raw Input", "raw input mouse mesa digitalizadora tablet controles"))
        {
            count++;
            bool newRaw = UiPrimitives.DrawToggle(
                new Rectangle(x, y, width, 44f),
                "Raw Input (Mouse relativo; desligue p/ Mesa)",
                _settings.RawInputEnabled,
                _fonts,
                theme,
                _audio,
                14,
                alpha,
                interactable);
            if (newRaw != _settings.RawInputEnabled)
            {
                _settings.RawInputEnabled = newRaw;
                changed = true;
            }
            y += 50f;
        }

        if (Show(SettingsTab.Controls, "Sensibilidade do Mouse", "sensibilidade sensitivity dpi mouse controles"))
        {
            count++;
            float newSens = UiPrimitives.DrawSlider(
                new Rectangle(x, y, width, 54f),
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
            y += 62f;
        }

        if (Show(SettingsTab.Controls, "Desativar Cliques do Mouse", "desativar cliques mouse botoes f10 controles"))
        {
            count++;
            bool newDisableMouse = UiPrimitives.DrawToggle(
                new Rectangle(x, y, width, 44f),
                "Desativar cliques do mouse no jogo",
                _settings.DisableMouseButtonsInGameplay,
                _fonts,
                theme,
                _audio,
                14,
                alpha,
                interactable);
            if (newDisableMouse != _settings.DisableMouseButtonsInGameplay)
            {
                _settings.DisableMouseButtonsInGameplay = newDisableMouse;
                changed = true;
            }
            y += 50f;
        }

        if (Show(SettingsTab.Controls, "Tamanho do Cursor", "cursor tamanho size ponteiro controles"))
        {
            count++;
            float sliderW = width - 64f;
            float newCursorSize = UiPrimitives.DrawSlider(
                new Rectangle(x, y, sliderW, 54f),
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

            Vector2 previewCenter = new(x + width - 28f, y + 28f);
            if (_skins?.Cursor is SkinSprite previewCursor && previewCursor.IsLoaded)
            {
                float baseScale = _settings.CursorSize * 0.50f;
                float pw = MathF.Min(44f, previewCursor.LogicalWidth * baseScale);
                float ph = MathF.Min(44f, previewCursor.LogicalHeight * baseScale);
                _skins.DrawSpriteCentered(previewCursor, previewCenter, pw, ph, 0f, UiTheme.WithAlpha(Color.White, alpha));
            }
            else
            {
                float previewR = 10.5f * _settings.CursorSize;
                Raylib.DrawCircleV(previewCenter, MathF.Min(22f, previewR * 0.96f), UiTheme.WithAlpha(theme.PrimaryAccent, 0.92f * alpha));
                Raylib.DrawCircleV(previewCenter, MathF.Min(16f, previewR * 0.72f), UiTheme.WithAlpha(theme.CursorCore, alpha));
                Raylib.DrawCircleV(previewCenter, MathF.Min(7f, previewR * 0.28f), UiTheme.WithAlpha(theme.SecondaryAccent, alpha));
            }
            y += 60f;
        }

        if (Show(SettingsTab.Controls, "Trilha do Cursor", "trilha trail rastro cursor controles"))
        {
            count++;
            bool newTrail = UiPrimitives.DrawToggle(
                new Rectangle(x, y, width, 44f),
                "Trilha do Cursor",
                _settings.CursorTrailEnabled,
                _fonts,
                theme,
                _audio,
                14,
                alpha,
                interactable);
            if (newTrail != _settings.CursorTrailEnabled)
            {
                _settings.CursorTrailEnabled = newTrail;
                changed = true;
            }
            y += 52f;
        }

        if (Show(SettingsTab.Controls, "Remapeador de Teclas", "teclas keybinds z x pausa retry atalhos controles"))
        {
            count++;
            _fonts.DrawText("Remapeador de Teclas (clique e pressione)", new Vector2(x + 4f, y), 13, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
            y += 22f;

            float colGap = 10f;
            float rowGap = 8f;
            float keyW = (width - colGap) * 0.5f;
            float keyH = 42f;

            DrawKeybindRow(new Rectangle(x, y, keyW, keyH), "Tecla 1", _settings.Key1, RemapTarget.Key1, theme, alpha, interactable);
            DrawKeybindRow(new Rectangle(x + keyW + colGap, y, keyW, keyH), "Tecla 2", _settings.Key2, RemapTarget.Key2, theme, alpha, interactable);
            DrawKeybindRow(new Rectangle(x, y + keyH + rowGap, keyW, keyH), "Pausa", _settings.PauseKey, RemapTarget.PauseKey, theme, alpha, interactable);
            DrawKeybindRow(new Rectangle(x + keyW + colGap, y + keyH + rowGap, keyW, keyH), "Retry", _settings.RetryKey, RemapTarget.RetryKey, theme, alpha, interactable);
            y += (keyH + rowGap) * 2f + 12f;
        }

        // ==================== ÁUDIO & SINCRONIA ====================
        if (Show(SettingsTab.Audio, "Volume Master", "volume geral master som audio"))
        {
            count++;
            float newMaster = UiPrimitives.DrawSlider(
                new Rectangle(x, y, width, 54f),
                "Volume Geral (Master)",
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
                audioChanged = true;
            }
            y += 62f;
        }

        if (Show(SettingsTab.Audio, "Volume Música", "volume musica trilha som audio"))
        {
            count++;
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
                audioChanged = true;
            }
            y += 62f;
        }

        if (Show(SettingsTab.Audio, "Volume Hitsounds", "volume hitsounds sfx efeitos cliques audio"))
        {
            count++;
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
                audioChanged = true;
            }
            y += 62f;
        }

        if (Show(SettingsTab.Audio, "Offset Global de Áudio", "offset sincronia latencia atraso ms calibrar audio"))
        {
            count++;
            int offsetRounded = (int)Math.Round(_settings.GlobalAudioOffsetMs);
            string offsetLabel = offsetRounded > 0 ? $"+{offsetRounded} ms" : $"{offsetRounded} ms";
            float newOffset = UiPrimitives.DrawSlider(
                new Rectangle(x, y, width, 54f),
                "Offset Global de Áudio (-150 a +150 ms)",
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
                audioChanged = true;
            }
            y += 66f;

            // Calibration metronome card ("Testar Ritmo")
            Rectangle calCard = new(x, y, width, 78f);
            UiPrimitives.DrawGlassPanel(calCard, theme, radius: 12f, highlighted: _beatTestActive, alpha: alpha);

            Rectangle testBtn = new(calCard.X + 12f, calCard.Y + 18f, 152f, 42f);
            if (UiPrimitives.DrawButton(
                    testBtn,
                    _beatTestActive ? "Parar Metrônomo" : "Testar Ritmo",
                    _fonts,
                    theme,
                    isPrimary: _beatTestActive,
                    isSelected: _beatTestActive,
                    audio: _audio,
                    fontSize: 13,
                    alpha: alpha,
                    interactable: interactable))
            {
                _beatTestActive = !_beatTestActive;
                _beatTestClockMs = 0.0;
                _lastAudioBeatIndex = -1;
                _beatRingFlash01 = 0f;
            }

            Vector2 ringCenter = new(calCard.X + calCard.Width - 36f, calCard.Y + calCard.Height * 0.5f);
            double phaseMs = ((_beatTestClockMs % BeatIntervalMs) + BeatIntervalMs) % BeatIntervalMs;
            float progress01 = (float)(phaseMs / BeatIntervalMs);
            float approachR = _beatTestActive ? 13f + (1f - progress01) * 16f : 13f;

            Raylib.DrawCircleV(ringCenter, 13f, UiTheme.WithAlpha(theme.PrimaryAccent, (_beatTestActive ? 0.24f + 0.45f * _beatRingFlash01 : 0.14f) * alpha));
            Raylib.DrawRing(ringCenter, 11f, 13.5f, 0f, 360f, 28, UiTheme.WithAlpha(theme.PrimaryAccent, alpha));

            if (_beatTestActive)
            {
                Raylib.DrawRing(ringCenter, approachR - 1.5f, approachR + 1.5f, 0f, 360f, 28, UiTheme.WithAlpha(theme.SecondaryAccent, (1f - progress01 * 0.45f) * alpha));
            }

            float descX = testBtn.X + testBtn.Width + 12f;
            float descMaxW = MathF.Max(48f, ringCenter.X - 30f - descX);
            string statusLine = _beatTestActive ? "Alinhe o som ao anel (120 BPM)" : "Calibrar sincronia áudio/visual";
            _fonts.DrawText(_fonts.TruncateWithEllipsis(statusLine, 13, descMaxW), new Vector2(descX, calCard.Y + 20f), 13, UiTheme.WithAlpha(theme.TextPrimary, alpha));
            _fonts.DrawText(_fonts.TruncateWithEllipsis($"Offset: {offsetLabel}", 12, descMaxW), new Vector2(descX, calCard.Y + 42f), 12, UiTheme.WithAlpha(theme.TextMuted, alpha));

            y += 90f;
        }

        if (audioChanged)
            _audio.ApplySettings(_settings);
        if (changed)
            _settingsDirty = true;

        return count;
    }

    private void DrawKeybindRow(Rectangle rect, string label, int keyCode, RemapTarget target, UiTheme theme, float alpha, bool interactable)
    {
        bool capturing = _remapTarget == target;
        string keyText = capturing ? "Tecla..." : InputManager.GetKeyDisplayName(keyCode);

        UiPrimitives.DrawGlassPanel(rect, theme, radius: 10f, highlighted: capturing, alpha: alpha);

        float btnW = capturing ? 92f : 74f;
        Rectangle keyBtn = new(rect.X + rect.Width - btnW - 6f, rect.Y + 5f, btnW, rect.Height - 10f);

        float labelMaxW = MathF.Max(26f, keyBtn.X - rect.X - 12f);
        string safeLabel = _fonts.TruncateWithEllipsis(label, 13, labelMaxW);
        Vector2 labelSize = _fonts.MeasureText(safeLabel, 13);
        _fonts.DrawText(
            safeLabel,
            new Vector2(rect.X + 10f, rect.Y + (rect.Height - labelSize.Y) * 0.5f),
            13,
            UiTheme.WithAlpha(theme.TextPrimary, alpha));

        if (UiPrimitives.DrawButton(
                keyBtn,
                keyText,
                _fonts,
                theme,
                isPrimary: capturing,
                isSelected: capturing,
                audio: _audio,
                fontSize: 12,
                alpha: alpha,
                interactable: interactable))
        {
            _remapTarget = capturing ? RemapTarget.None : target;
            while (Raylib.GetKeyPressed() != 0) { }
        }
    }

    private void HandleSearchTyping()
    {
        int codepoint;
        while ((codepoint = Raylib.GetCharPressed()) > 0)
        {
            if (_searchQuery.Length < 40 && codepoint >= 32 && codepoint != 127)
            {
                _searchQuery += char.ConvertFromUtf32(codepoint);
                _scrollOffset = 0f;
                _targetScrollOffset = 0f;
            }
        }

        if ((Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) &&
            _searchQuery.Length > 0)
        {
            _searchQuery = _searchQuery[..^1];
            _scrollOffset = 0f;
            _targetScrollOffset = 0f;
        }
    }

    private void HandleKeyRemapCapture()
    {
        int key = Raylib.GetKeyPressed();
        if (key <= 0)
            return;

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

        long prevVisBeat = (long)Math.Floor(prevClock / BeatIntervalMs);
        long currVisBeat = (long)Math.Floor(_beatTestClockMs / BeatIntervalMs);
        if (currVisBeat > prevVisBeat)
            _beatRingFlash01 = 1.0f;

        double shiftedTime = _beatTestClockMs - _settings.GlobalAudioOffsetMs;
        long audioBeat = (long)Math.Floor(shiftedTime / BeatIntervalMs);
        if (audioBeat > _lastAudioBeatIndex)
        {
            _lastAudioBeatIndex = audioBeat;
            _audio.Mixer.TriggerHitsound(SoundEffectId.HitNormal);
        }
    }

    private void BeginClose()
    {
        if (_isClosing)
            return;

        if (_settingsDirty)
            SaveSettingsSafe();

        _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
        _searchFocused = false;
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        _beatTestActive = false;
        _isClosing = true;
    }

    private void SwitchTab(SettingsTab tab)
    {
        if (_activeTab == tab)
            return;

        _activeTab = tab;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
        _activeDragId = 0;
        _remapTarget = RemapTarget.None;
        if (tab != SettingsTab.Audio)
            _beatTestActive = false;
    }

    private void RunImportSkinDialog()
    {
        if (_skins is null)
            return;

        if (_openSkinBrowser is not null)
        {
            _openSkinBrowser(ImportSkinFromPath);
            return;
        }

        string? path = NativeFileDialog.OpenSkinFileDialog();
        if (!string.IsNullOrWhiteSpace(path))
            ImportSkinFromPath(path);
    }

    private void ImportSkinFromPath(string path)
    {
        if (_skins is null || string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            InstalledSkinInfo imported = _skins.ImportAndActivate(path);
            _settings.ActiveSkinId = imported.SkinId;
            _settingsDirty = true;
            SaveSettingsSafe();
            _audio.Mixer.TriggerHitsound(SoundEffectId.HitNormal);
            _skinStatusMsg = $"Skin '{imported.DisplayName}' ativada!";
            _skinStatusTimerSec = 5.0f;
        }
        catch (Exception ex)
        {
            _skinStatusMsg = $"Erro ao importar skin: {ex.Message}";
            _skinStatusTimerSec = 5.0f;
        }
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

    private static void DrawTabVectorIcon(SettingsTab tab, Vector2 center, Color col)
    {
        switch (tab)
        {
            case SettingsTab.Visual:
                // Layered diamonds / parallax planes icon
                Raylib.DrawRing(center, 7f, 9.5f, 0f, 360f, 20, col);
                Raylib.DrawCircleV(center, 3.2f, col);
                break;

            case SettingsTab.Gameplay:
                // Concentric osu! hit circle + approach ring icon
                Raylib.DrawRing(center, 9.5f, 11.2f, 0f, 360f, 24, UiTheme.WithAlpha(col, 0.65f));
                Raylib.DrawRing(center, 4.5f, 6.8f, 0f, 360f, 20, col);
                break;

            case SettingsTab.Controls:
                // Pointer / reticle icon
                Raylib.DrawCircleLines((int)center.X, (int)center.Y, 7f, col);
                Raylib.DrawLineEx(center - new Vector2(10f, 0f), center - new Vector2(4f, 0f), 1.8f, col);
                Raylib.DrawLineEx(center + new Vector2(4f, 0f), center + new Vector2(10f, 0f), 1.8f, col);
                Raylib.DrawLineEx(center - new Vector2(0f, 10f), center - new Vector2(0f, 4f), 1.8f, col);
                Raylib.DrawLineEx(center + new Vector2(0f, 4f), center + new Vector2(0f, 10f), 1.8f, col);
                break;

            case SettingsTab.Audio:
                // Equalizer wave bars icon
                Raylib.DrawRectangleRounded(new Rectangle(center.X - 9f, center.Y - 3f, 3.5f, 10f), 0.5f, 4, col);
                Raylib.DrawRectangleRounded(new Rectangle(center.X - 3.5f, center.Y - 9f, 3.5f, 16f), 0.5f, 4, col);
                Raylib.DrawRectangleRounded(new Rectangle(center.X + 2f, center.Y - 5f, 3.5f, 12f), 0.5f, 4, col);
                Raylib.DrawRectangleRounded(new Rectangle(center.X + 7.5f, center.Y - 7f, 3.5f, 14f), 0.5f, 4, col);
                break;
        }
    }

    private static string GetTabTitle(SettingsTab tab) => tab switch
    {
        SettingsTab.Visual => "VISUAL, PARALAXE & SKINS",
        SettingsTab.Gameplay => "GAMEPLAY & APPROACH RATE (AR)",
        SettingsTab.Controls => "CONTROLES, MOUSE & TECLAS",
        SettingsTab.Audio => "ÁUDIO, VOLUME & OFFSET",
        _ => "CONFIGURAÇÕES"
    };

    private static string NormalizeSearchText(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string decomposed = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        for (int i = 0; i < decomposed.Length; i++)
        {
            char c = decomposed[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString();
    }

    private enum SettingsTab
    {
        Visual,
        Gameplay,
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
