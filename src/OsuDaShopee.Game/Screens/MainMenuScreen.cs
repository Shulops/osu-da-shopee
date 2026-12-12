using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// osu!lazer-inspired interactive main menu featuring a deep plum/neon aesthetic (#1C171E / #221A26
/// with #FF66AA, #66CCFF, #FFCC22 accents), smooth cursor-driven multi-layer parallax,
/// a pulsing interactive central emblem button, and sheared parallelogram navigation buttons with OutQuint easing.
/// </summary>
public sealed class MainMenuScreen : IGameScreen
{
    private const int TriangleCount = 24;
    private const float ExpandAnimDurationSec = 0.42f;

    private readonly UserSettings _settings;
    private readonly ThemeManager _themes;
    private readonly ShaderLibrary _shaders;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly ScreenManager _screens;
    private readonly Action _onPlay;
    private readonly Action _onImport;
    private readonly Action _onOpenSettings;
    private readonly Action _onQuit;
    private readonly Func<int>? _getSongCount;
    private readonly GitHubUpdateChecker? _updateChecker;

    private readonly ParallaxController _parallax = new();
    private readonly FloatingTriangle[] _triangles = new FloatingTriangle[TriangleCount];
    private readonly float[] _buttonHover = new float[4];
    private readonly bool[] _buttonWasHovered = new bool[4];
    private readonly float[] _spectrumBars = new float[32];

    private double _timeSec;
    private bool _expanded = true;
    private float _expandRaw01;
    private float _emblemHover01;
    private bool _emblemWasHovered;
    private float _rippleAgeSec = 10f;
    private float _energySmoothed;

    public MainMenuScreen(
        UserSettings settings,
        ThemeManager themes,
        ShaderLibrary shaders,
        FontManager fonts,
        AudioEngine audio,
        ScreenManager screens,
        Action onPlay,
        Action onImport,
        Action onOpenSettings,
        Action onQuit,
        Func<int>? getSongCount = null,
        GitHubUpdateChecker? updateChecker = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(shaders);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(screens);
        ArgumentNullException.ThrowIfNull(onPlay);
        ArgumentNullException.ThrowIfNull(onImport);
        ArgumentNullException.ThrowIfNull(onOpenSettings);
        ArgumentNullException.ThrowIfNull(onQuit);

        _settings = settings;
        _themes = themes;
        _shaders = shaders;
        _fonts = fonts;
        _audio = audio;
        _screens = screens;
        _onPlay = onPlay;
        _onImport = onImport;
        _onOpenSettings = onOpenSettings;
        _onQuit = onQuit;
        _getSongCount = getSongCount;
        _updateChecker = updateChecker;

        InitializeTriangles();
    }

    public bool IsExpanded => _expanded;

    public void SetExpanded(bool expanded, bool immediate = false)
    {
        _expanded = expanded;
        if (immediate)
            _expandRaw01 = expanded ? 1f : 0f;
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _parallax.Reset();
        _expandRaw01 = 0f;
        _expanded = true;
        _emblemHover01 = 0f;
        _emblemWasHovered = false;
        _rippleAgeSec = 0.05f;
        Array.Clear(_buttonHover);
        Array.Clear(_buttonWasHovered);
    }

    public void OnExit()
    {
        // Keep audio quiet unless user explicitly starts preview in SongSelect.
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        float dt = (float)safeDt;
        _timeSec += safeDt;

        _audio.ApplySettings(_settings);
        _audio.UpdateClock(safeDt * 1000.0);

        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        Vector2 mouse = Raylib.GetMousePosition();
        _parallax.Update(mouse, screenW, screenH, safeDt);

        float targetExpand = _expanded ? 1f : 0f;
        float step = dt / ExpandAnimDurationSec;
        if (_expandRaw01 < targetExpand)
            _expandRaw01 = MathF.Min(targetExpand, _expandRaw01 + step);
        else if (_expandRaw01 > targetExpand)
            _expandRaw01 = MathF.Max(targetExpand, _expandRaw01 - step * 1.25f);

        if (_rippleAgeSec < 2.0f)
            _rippleAgeSec += dt;

        for (int i = 0; i < _triangles.Length; i++)
        {
            _triangles[i].NormY -= _triangles[i].SpeedY * dt;
            if (_triangles[i].NormY < -0.14f)
                _triangles[i].NormY = 1.14f;
        }

        if (_screens.HasOverlay || _screens.IsTransitioning)
            return;

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.O))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onOpenSettings();
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.Space))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            _onPlay();
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            _expanded = !_expanded;
            _rippleAgeSec = 0f;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        bool blocked = _screens.HasOverlay || _screens.IsTransitioning;

        // Keep parallax reacting smoothly behind the translucent Settings Drawer!
        if (_screens.HasOverlay)
            _parallax.Update(Raylib.GetMousePosition(), screenW, screenH, Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f));

        float rawEnergy = ScreenUiHelper.ComputeSpectrumEnergy(_audio, _spectrumBars);
        _energySmoothed = _energySmoothed * 0.82f + rawEnergy * 0.18f;

        float intensity = _settings.ParallaxIntensity;
        float bgOverscan = ParallaxController.ComputeOverscanScale(ParallaxController.DefaultBackgroundShiftPx, intensity, screenW, screenH);
        Vector2 bgOffset = _parallax.GetLayerOffset(ParallaxController.DefaultBackgroundShiftPx, intensity, invert: true);
        Vector2 midOffset = _parallax.GetLayerOffset(18f, intensity, invert: true);
        Vector2 uiOffset = _parallax.GetLayerOffset(ParallaxController.DefaultMenuShiftPx, intensity, invert: false);

        // 1. Full-screen parallax backdrop (deep #1C171E osu!lazer palette by default)
        float bgDim = Math.Clamp(Math.Max(0.28f, _settings.BackgroundDim * 0.55f), 0f, 0.85f);
        ScreenUiHelper.DrawFullScreenBackdrop(null, _shaders, theme, (float)_timeSec, _energySmoothed, bgDim, screenW, screenH, bgOffset, bgOverscan);

        // 2. Drifting osu!lazer geometric triangles layer (intermediate parallax plane)
        RenderFloatingTriangles(screenW, screenH, midOffset, theme);

        // 3. Subtle sheared diagonal top & bottom accent ribbons + Update Banner (if newer version exists!)
        RenderTopAndBottomBars(screenW, screenH, theme, blocked);
        if (_updateChecker?.AvailableUpdate is { } updateInfo)
            RenderUpdateNotificationBanner(screenW, theme, updateInfo, blocked);

        // 4. Interactive Central Emblem + Fanning Sheared Parallelogram Buttons
        float expandEased = UiMotion.OutQuint(_expandRaw01);
        float emblemRadius = Math.Clamp(MathF.Min(screenW, screenH) * 0.145f, 92f, 152f);

        float centerX = screenW * 0.5f + uiOffset.X;
        float centerY = screenH * 0.5f + uiOffset.Y;

        // When expanded, the central emblem glides smoothly left while the 4 parallelogram buttons unfold to its right!
        float dockShiftLeft = Math.Clamp(screenW * 0.23f, 210f, 380f);
        Vector2 emblemCenter = new(centerX - dockShiftLeft * expandEased, centerY);

        // Draw button ribbon behind the emblem so buttons emerge seamlessly from inside the logo (osu!lazer signature!)
        RenderSlantedMenuButtons(emblemCenter, emblemRadius, expandEased, screenW, theme, blocked);

        // Draw interactive central osu!lazer emblem on top
        RenderInteractiveCentralEmblem(emblemCenter, emblemRadius, expandEased, theme, blocked);
    }

    private void RenderFloatingTriangles(int screenW, int screenH, Vector2 midOffset, UiTheme theme)
    {
        Color pink = theme.PrimaryAccent;
        Color cyan = theme.SecondaryAccent;
        Color yellow = theme.Id == VisualThemeId.NeonGlass
            ? new Color(0xFF, 0xCC, 0x22, 255)
            : theme.NormalColor;

        for (int i = 0; i < _triangles.Length; i++)
        {
            FloatingTriangle tri = _triangles[i];
            float depthScale = 0.55f + tri.Depth * 0.85f;
            float cx = tri.NormX * screenW + midOffset.X * depthScale;
            float cy = tri.NormY * screenH + midOffset.Y * depthScale;
            float r = tri.Radius * (0.85f + 0.15f * MathF.Sin((float)_timeSec * 0.9f + tri.Phase));

            Color baseCol = (i % 3) switch
            {
                0 => pink,
                1 => cyan,
                _ => yellow
            };
            float alpha = (theme.IsLightMode ? 0.08f : 0.10f) * tri.Depth;

            // Visual CCW equilateral triangle pointing upward in Raylib +Y-down screen space:
            // top -> bottom-left -> bottom-right
            Vector2 v0 = new(cx, cy - r);
            Vector2 v1 = new(cx - r * 0.866f, cy + r * 0.5f);
            Vector2 v2 = new(cx + r * 0.866f, cy + r * 0.5f);

            Raylib.DrawTriangle(v0, v1, v2, UiTheme.WithAlpha(baseCol, alpha));
            Raylib.DrawLineEx(v0, v1, 1.1f, UiTheme.WithAlpha(baseCol, alpha * 2.1f));
            Raylib.DrawLineEx(v1, v2, 1.1f, UiTheme.WithAlpha(baseCol, alpha * 2.1f));
            Raylib.DrawLineEx(v2, v0, 1.1f, UiTheme.WithAlpha(baseCol, alpha * 2.1f));
        }
    }

    private void RenderSlantedMenuButtons(
        Vector2 emblemCenter,
        float emblemRadius,
        float expandEased,
        int screenW,
        UiTheme theme,
        bool blocked)
    {
        if (expandEased <= 0.01f)
            return;

        Color pink = theme.PrimaryAccent;
        Color cyan = theme.SecondaryAccent;
        Color yellow = theme.Id == VisualThemeId.NeonGlass
            ? new Color(0xFF, 0xCC, 0x22, 255)
            : theme.EasyColor;
        Color crimson = theme.IsLightMode
            ? new Color(185, 28, 28, 255)
            : new Color(244, 63, 94, 255);

        (string Title, string Sub, Color Accent, bool Primary, Action Callback)[] items =
        [
            ("JOGAR", "Selecionar músicas e mapas", pink, true, _onPlay),
            ("IMPORTAR", ".mp3 · .osz · .osu · .osk", cyan, false, _onImport),
            ("CONFIGURAÇÕES", "Paralaxe · AR · Áudio · Skins", yellow, false, _onOpenSettings),
            ("SAIR", "Fechar o aplicativo", crimson, false, _onQuit)
        ];

        float btnH = Math.Clamp(emblemRadius * 0.56f, 60f, 82f);
        float gapY = 14f;
        float totalH = items.Length * btnH + (items.Length - 1) * gapY;
        float startY = emblemCenter.Y - totalH * 0.5f;

        float availRight = MathF.Max(280f, screenW - (emblemCenter.X + emblemRadius * 0.85f) - 64f);
        float baseBtnW = Math.Clamp(availRight * 0.86f, 320f, 520f);
        float skewPx = 20f;
        float dt = Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f);
        Vector2 mouse = Raylib.GetMousePosition();

        // Backing dark translucent ribbon bar behind the buttons (osu!lazer #221A26 surface)
        float ribbonH = totalH + 44f;
        Rectangle ribbonRect = new(
            emblemCenter.X - 24f,
            startY - 22f,
            (baseBtnW + emblemRadius + 96f) * expandEased,
            ribbonH);
        UiPrimitives.DrawParallelogram(
            ribbonRect,
            skewPx * 1.4f,
            UiTheme.WithAlpha(theme.PanelFill, (theme.IsLightMode ? 0.72f : 0.78f) * expandEased));
        UiPrimitives.DrawParallelogramLines(
            ribbonRect,
            skewPx * 1.4f,
            1.2f,
            UiTheme.WithAlpha(theme.PanelBorder, 0.65f * expandEased));

        for (int i = 0; i < items.Length; i++)
        {
            // Staggered OutQuint cascade per button
            float staggerT = Math.Clamp((_expandRaw01 - i * 0.07f) / 0.75f, 0f, 1f);
            float itemEased = UiMotion.OutQuint(staggerT);
            if (itemEased <= 0.01f)
                continue;

            float y = startY + i * (btnH + gapY);
            // Slight stair-step stagger mirroring the slanted parallelogram silhouette
            float stairOffset = (1.5f - i) * 10f;
            float targetX = emblemCenter.X + emblemRadius * 0.82f + stairOffset;
            float drawX = emblemCenter.X + (targetX - emblemCenter.X) * itemEased;
            float width = baseBtnW * (0.72f + 0.28f * itemEased);

            Rectangle rect = new(drawX, y, width, btnH);
            bool hovered = !blocked && expandEased > 0.7f && UiPrimitives.CheckPointInParallelogram(mouse, rect, skewPx);
            if (hovered && !_buttonWasHovered[i])
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
            _buttonWasHovered[i] = hovered;

            _buttonHover[i] = UiMotion.Damp(_buttonHover[i], hovered ? 1f : 0f, 0.055f, dt);
            float easedHover = UiMotion.OutQuint(_buttonHover[i]);

            // Slide button gently to the right on hover for responsive osu!lazer feel
            Rectangle shiftedRect = new(rect.X + easedHover * 18f, rect.Y, rect.Width, rect.Height);

            if (UiPrimitives.DrawSlantedButton(
                    shiftedRect,
                    items[i].Title,
                    items[i].Sub,
                    _fonts,
                    theme,
                    skewPx: skewPx,
                    hoverExpand01: easedHover,
                    isPrimary: items[i].Primary,
                    isSelected: false,
                    accentOverride: items[i].Accent,
                    audio: _audio,
                    fontSize: items[i].Primary ? 23 : 19,
                    alpha: itemEased,
                    enabled: true,
                    interactable: !blocked && expandEased > 0.7f))
            {
                items[i].Callback();
            }
        }
    }

    private void RenderInteractiveCentralEmblem(
        Vector2 center,
        float baseRadius,
        float expandEased,
        UiTheme theme,
        bool blocked)
    {
        float dt = Math.Clamp(Raylib.GetFrameTime(), 0f, 0.05f);
        Vector2 mouse = Raylib.GetMousePosition();
        bool hovered = !blocked && Vector2.Distance(mouse, center) <= baseRadius * 1.06f;

        if (hovered && !_emblemWasHovered)
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        _emblemWasHovered = hovered;

        bool pressed = hovered && Raylib.IsMouseButtonDown(MouseButton.Left);
        if (hovered && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _expanded = !_expanded;
            _rippleAgeSec = 0f;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
        }

        _emblemHover01 = UiMotion.Damp(_emblemHover01, hovered ? 1f : 0f, 0.06f, dt);
        float hoverEase = UiMotion.OutQuint(_emblemHover01);

        float idlePulse = 1f + 0.018f * MathF.Sin((float)_timeSec * 3.1f) + _energySmoothed * 0.055f;
        float radius = baseRadius * idlePulse * (1f + 0.085f * hoverEase) * (pressed ? 0.94f : 1f);

        Color pink = theme.PrimaryAccent;
        Color cyan = theme.SecondaryAccent;
        Color yellow = theme.Id == VisualThemeId.NeonGlass
            ? new Color(0xFF, 0xCC, 0x22, 255)
            : theme.NormalColor;

        // Expanding shockwave ripple when clicked
        if (_rippleAgeSec < 0.75f)
        {
            float rt = UiMotion.OutQuint(_rippleAgeSec / 0.75f);
            float rippleR = radius * (1.02f + rt * 0.75f);
            float rippleA = (1f - rt) * 0.65f;
            Raylib.DrawRing(center, rippleR - 3.5f, rippleR + 1.5f, 0f, 360f, 64, UiTheme.WithAlpha(pink, rippleA));
        }

        // Ambient multi-layered halo glow
        if (!theme.IsLightMode)
        {
            Raylib.DrawCircleV(center, radius * 1.32f, UiTheme.WithAlpha(pink, 0.12f + 0.08f * hoverEase));
            Raylib.DrawCircleV(center, radius * 1.15f, UiTheme.WithAlpha(cyan, 0.09f + 0.07f * hoverEase));
        }

        // Rotating segmented accent arcs (pink + cyan + yellow signature triad)
        float rotDeg = (float)(_timeSec * 24.0);
        Raylib.DrawRing(center, radius + 9f, radius + 13.5f, rotDeg, rotDeg + 115f, 32, UiTheme.WithAlpha(cyan, 0.85f));
        Raylib.DrawRing(center, radius + 9f, radius + 13.5f, rotDeg + 145f, rotDeg + 235f, 24, UiTheme.WithAlpha(yellow, 0.85f));
        Raylib.DrawRing(center, radius + 9f, radius + 13.5f, rotDeg + 265f, rotDeg + 340f, 24, UiTheme.WithAlpha(pink, 0.85f));

        // Core osu!lazer circular emblem body
        Color outerRingCol = Color.White;
        Color coreFill = theme.Id == VisualThemeId.MonochromeDark
            ? new Color(26, 28, 36, 255)
            : UiTheme.LerpColor(theme.PanelFill, pink, hovered ? 0.86f : 0.74f);

        Raylib.DrawCircleV(center + new Vector2(0f, 8f), radius, new Color(0, 0, 0, 125));
        Raylib.DrawCircleV(center, radius, coreFill);

        // Subtle inner radial highlight
        Raylib.DrawCircleV(center - new Vector2(radius * 0.14f, radius * 0.18f), radius * 0.70f, UiTheme.WithAlpha(Color.White, hovered ? 0.16f : 0.10f));

        // Crisp double outer ring
        Raylib.DrawRing(center, radius - 7.5f, radius, 0f, 360f, 72, outerRingCol);
        Raylib.DrawRing(center, radius - 14f, radius - 11.5f, 0f, 360f, 64, UiTheme.WithAlpha(Color.White, 0.42f));

        // Emblem typography
        Color textCol = theme.IsLightMode && theme.Id == VisualThemeId.MonochromeLight
            ? Color.White
            : Color.White;
        int mainTitleSize = Math.Clamp((int)MathF.Round(radius * 0.34f), 28, 48);
        int subTitleSize = Math.Clamp((int)MathF.Round(radius * 0.135f), 13, 20);

        _fonts.DrawTextCentered("osu!", new Vector2(center.X, center.Y - radius * 0.18f), mainTitleSize, textCol, bold: true);
        _fonts.DrawTextCentered("DA SHOPEE", new Vector2(center.X, center.Y + radius * 0.17f), subTitleSize, UiTheme.WithAlpha(textCol, 0.94f), bold: true);

        string badgeText = _expanded ? "LAZER EDITION" : "CLIQUE PARA ABRIR";
        _fonts.DrawTextCentered(
            badgeText,
            new Vector2(center.X, center.Y + radius * 0.42f),
            12,
            UiTheme.WithAlpha(yellow, 0.96f),
            bold: true);

        // Subtle hint beneath emblem when collapsed
        if (expandEased < 0.15f)
        {
            float hintAlpha = (1f - expandEased / 0.15f) * (0.65f + 0.35f * MathF.Sin((float)_timeSec * 2.8f));
            _fonts.DrawTextCentered(
                "Clique no emblema central ou pressione Enter para jogar",
                new Vector2(center.X, center.Y + radius + 36f),
                16,
                UiTheme.WithAlpha(theme.TextPrimary, hintAlpha),
                bold: true);
        }
    }

    private void RenderTopAndBottomBars(int screenW, int screenH, UiTheme theme, bool blocked)
    {
        float barH = 54f;

        // Top translucent osu!lazer status strip (#221A26)
        Color stripFill = UiTheme.WithAlpha(theme.PanelFill, theme.IsLightMode ? 0.86f : 0.84f);
        Raylib.DrawRectangle(0, 0, screenW, (int)barH, stripFill);
        Raylib.DrawLineEx(new Vector2(0f, barH), new Vector2(screenW, barH), 1.5f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.55f));

        // Left: quick Settings drawer trigger button (slanted pill)
        Rectangle quickSettings = new(18f, 9f, 178f, 36f);
        if (UiPrimitives.DrawSlantedButton(
                quickSettings,
                "CONFIGURAÇÕES",
                null,
                _fonts,
                theme,
                skewPx: 10f,
                isPrimary: false,
                accentOverride: theme.PrimaryAccent,
                audio: _audio,
                fontSize: 13,
                interactable: !blocked) && !blocked)
        {
            _onOpenSettings();
        }

        // Center-left info badges
        int songCount = _getSongCount?.Invoke() ?? 0;
        string countBadge = songCount == 1 ? "1 música na biblioteca" : $"{songCount} músicas na biblioteca";
        _fonts.DrawText(countBadge, new Vector2(216f, 18f), 14, theme.TextMuted, bold: true);

        // Right: Active theme + Parallax indicator
        string parallaxPct = $"{(int)MathF.Round(_settings.ParallaxIntensity * 100f)}%";
        string arBadge = _settings.ApproachRateOverride > 0.05f
            ? $"AR {_settings.ApproachRateOverride:F1} (MOD)"
            : "AR Auto";
        string statusRight = $"{theme.DisplayName}  ·  Paralaxe {parallaxPct}  ·  {arBadge}";
        _fonts.DrawTextRight(statusRight, new Vector2(screenW - 22f, 18f), 14, theme.SecondaryAccent, bold: true);

        // Bottom subtle footer ribbon
        float footH = 40f;
        float footY = screenH - footH;
        Raylib.DrawRectangle(0, (int)footY, screenW, (int)footH, UiTheme.WithAlpha(theme.PanelFill, 0.72f));
        Raylib.DrawLineEx(new Vector2(0f, footY), new Vector2(screenW, footY), 1.0f, UiTheme.WithAlpha(theme.PanelBorder, 0.45f));

        _fonts.DrawText(
            "Enter: Jogar   ·   Ctrl+O: Gaveta de Configurações   ·   F11: Tela Cheia",
            new Vector2(22f, footY + 12f),
            13,
            theme.TextMuted);

        _fonts.DrawTextRight(
            $"OSU DA SHOPEE v{AppVersionInfo.CurrentVersion}  ·  DSP v4 + osu!lazer UI",
            new Vector2(screenW - 22f, footY + 12f),
            13,
            UiTheme.WithAlpha(theme.PrimaryAccent, 0.90f),
            bold: true);
    }

    private void RenderUpdateNotificationBanner(int screenW, UiTheme theme, UpdateAvailableInfo update, bool blocked)
    {
        float bannerW = Math.Clamp(screenW - 64f, 640f, 1080f);
        float bannerH = 68f;
        float bannerX = (screenW - bannerW) * 0.5f;
        float bannerY = 66f;
        Rectangle rect = new(bannerX, bannerY, bannerW, bannerH);

        Color gold = new(0xFF, 0xCC, 0x22, 255);
        UiPrimitives.DrawGlassPanel(rect, theme, radius: 14f, highlighted: true, accentOverride: gold, opaqueBackdrop: true);

        // Left glowing accent pill
        Raylib.DrawRectangleRounded(new Rectangle(rect.X + 8f, rect.Y + 12f, 5f, rect.Height - 24f), 0.5f, 4, gold);

        float dismissW = 86f;
        float downloadW = 198f;
        float btnH = 38f;
        float btnY = rect.Y + (rect.Height - btnH) * 0.5f;

        Rectangle dismissRect = new(rect.X + rect.Width - 14f - dismissW, btnY, dismissW, btnH);
        Rectangle downloadRect = new(dismissRect.X - 10f - downloadW, btnY, downloadW, btnH);

        float textX = rect.X + 24f;
        float textMaxW = MathF.Max(180f, downloadRect.X - textX - 16f);

        string title = _fonts.TruncateWithEllipsis(
            $"NOVA VERSÃO DISPONÍVEL: {update.LatestTag}  (atual: v{update.CurrentVersion})",
            15,
            textMaxW,
            bold: true);
        _fonts.DrawText(title, new Vector2(textX, rect.Y + 13f), 15, gold, bold: true);

        string instruction = _fonts.TruncateWithEllipsis(
            "Como atualizar: baixe o novo OsuDaShopee.exe e substitua o .exe antigo na pasta do jogo (suas músicas e skins continuam salvas!).",
            12,
            textMaxW);
        _fonts.DrawText(instruction, new Vector2(textX, rect.Y + 38f), 12, theme.TextPrimary);

        if (UiPrimitives.DrawButton(
                downloadRect,
                "Baixar Nova Versão",
                _fonts,
                theme,
                isPrimary: true,
                accentOverride: theme.SecondaryAccent,
                audio: _audio,
                fontSize: 13,
                enabled: !blocked) && !blocked)
        {
            _updateChecker?.OpenDownloadInBrowser();
        }

        if (UiPrimitives.DrawButton(
                dismissRect,
                "Depois",
                _fonts,
                theme,
                isPrimary: false,
                audio: _audio,
                fontSize: 13,
                enabled: !blocked) && !blocked)
        {
            _updateChecker?.Dismiss();
        }
    }

    private void InitializeTriangles()
    {
        var rng = new Random(20261211);
        for (int i = 0; i < _triangles.Length; i++)
        {
            _triangles[i] = new FloatingTriangle
            {
                NormX = (float)rng.NextDouble(),
                NormY = (float)rng.NextDouble(),
                Radius = 26f + (float)rng.NextDouble() * 76f,
                SpeedY = 0.014f + (float)rng.NextDouble() * 0.032f,
                Depth = 0.35f + (float)rng.NextDouble() * 0.65f,
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0)
            };
        }
    }

    private struct FloatingTriangle
    {
        public float NormX;
        public float NormY;
        public float Radius;
        public float SpeedY;
        public float Depth;
        public float Phase;
    }
}
