using System.Globalization;
using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.UI;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

public enum ImportBrowserFilter
{
    AllSupported,
    AudioMp3,
    OsuMaps,
    OsuSkins
}

/// <summary>
/// Built-in, zero-Alt+Tab in-game file browser overlay for importing .mp3 songs, .osz/.osu beatmaps,
/// and .osk / folder osu! skins directly inside borderless fullscreen gameplay without opening Win32 modals behind the window.
/// </summary>
public sealed class ImportBrowserOverlay : IGameScreen
{
    private const float RowHeight = 46f;
    private const float RowGap = 4f;
    private const double DoubleClickWindowSec = 0.36;

    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly List<QuickPlace> _quickPlaces = new();
    private readonly List<BrowserEntry> _allEntries = new();
    private readonly List<BrowserEntry> _filteredEntries = new();

    private Action<string>? _onFileSelected;
    private Action? _onClosed;
    private Func<BeatmapFocusMode>? _getFocusMode;
    private Action<BeatmapFocusMode>? _onFocusModeChanged;
    private string _title = "Importar Arquivo";
    private ImportBrowserFilter _filter = ImportBrowserFilter.AllSupported;
    private string _currentDirectory = string.Empty;
    private string _searchQuery = string.Empty;
    private bool _searchFocused;

    private int _selectedIndex = -1;
    private int _lastClickedIndex = -1;
    private double _lastClickTimeSec = -10.0;
    private float _scrollOffset;
    private float _targetScrollOffset;
    private double _openAnimSec;
    private double _clockSec;
    private bool _justOpened;
    private string _errorMessage = string.Empty;

    public ImportBrowserOverlay(ThemeManager themes, FontManager fonts, AudioEngine audio)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);

        _themes = themes;
        _fonts = fonts;
        _audio = audio;

        BuildQuickPlaces();
        _currentDirectory = ResolveInitialDirectory();
    }

    public void Configure(
        ImportBrowserFilter defaultFilter,
        string title,
        Action<string> onFileSelected,
        Action onClosed,
        Func<BeatmapFocusMode>? getFocusMode = null,
        Action<BeatmapFocusMode>? onFocusModeChanged = null)
    {
        _filter = defaultFilter;
        _title = string.IsNullOrWhiteSpace(title) ? "Importar Arquivo" : title;
        _onFileSelected = onFileSelected;
        _onClosed = onClosed;
        _getFocusMode = getFocusMode;
        _onFocusModeChanged = onFocusModeChanged;
        _searchQuery = string.Empty;
        _searchFocused = false;
        _selectedIndex = -1;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
        _errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(_currentDirectory) || !Directory.Exists(_currentDirectory))
            _currentDirectory = ResolveInitialDirectory();

        RefreshDirectoryEntries();
    }

    public void OnEnter()
    {
        Raylib.EnableCursor();
        _openAnimSec = 0.0;
        _justOpened = true;
        _searchFocused = false;
        BuildQuickPlaces();
        RefreshDirectoryEntries();
    }

    public void OnExit()
    {
        _searchFocused = false;
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _openAnimSec += safeDt;
        _clockSec += safeDt;

        float scrollLerp = 1f - MathF.Exp(-(float)safeDt * 18f);
        _scrollOffset += (_targetScrollOffset - _scrollOffset) * scrollLerp;

        if (_justOpened)
        {
            _justOpened = false;
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            if (_searchFocused)
            {
                _searchFocused = false;
                return;
            }
            CloseBrowser();
            return;
        }

        if (_searchFocused)
        {
            HandleSearchTyping();
            return;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Backspace))
        {
            NavigateUp();
            return;
        }

        if (_filteredEntries.Count > 0)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.Down))
            {
                _selectedIndex = Math.Clamp(_selectedIndex + 1, 0, _filteredEntries.Count - 1);
                EnsureSelectedVisible();
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover, 0.55f);
            }
            else if (Raylib.IsKeyPressed(KeyboardKey.Up))
            {
                _selectedIndex = _selectedIndex <= 0 ? 0 : _selectedIndex - 1;
                EnsureSelectedVisible();
                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover, 0.55f);
            }
            else if (Raylib.IsKeyPressed(KeyboardKey.Enter) && _selectedIndex >= 0 && _selectedIndex < _filteredEntries.Count)
            {
                ActivateEntry(_filteredEntries[_selectedIndex]);
            }
        }
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float openT = (float)Math.Clamp(_openAnimSec / 0.16, 0.0, 1.0);
        float eased = 1f - MathF.Pow(1f - openT, 3f);

        // Soft full-screen dim backdrop
        Color backdrop = theme.IsLightMode
            ? new Color((byte)15, (byte)23, (byte)42, (byte)(138 * eased))
            : new Color((byte)3, (byte)6, (byte)12, (byte)(216 * eased));
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        float modalW = Math.Clamp(screenW * 0.78f, 820f, 1260f);
        float modalH = Math.Clamp(screenH * 0.80f, 540f, 780f);
        modalW = Math.Min(modalW, Math.Max(420f, screenW - 36f));
        modalH = Math.Min(modalH, Math.Max(360f, screenH - 36f));

        float scale = 0.95f + 0.05f * eased;
        float drawW = modalW * scale;
        float drawH = modalH * scale;
        Rectangle modal = new((screenW - drawW) * 0.5f, (screenH - drawH) * 0.5f, drawW, drawH);

        Vector2 mouse = Raylib.GetMousePosition();
        if (!_justOpened && Raylib.IsMouseButtonPressed(MouseButton.Left) && !Raylib.CheckCollisionPointRec(mouse, modal))
        {
            CloseBrowser();
            return;
        }

        // Modal glass card
        UiPrimitives.DrawGlassPanel(modal, theme, radius: 18f, highlighted: true, accentOverride: theme.PrimaryAccent, alpha: eased, opaqueBackdrop: true);

        float pad = 22f;
        float headerY = modal.Y + pad;

        // Title + subtitle
        _fonts.DrawText(_title, new Vector2(modal.X + pad, headerY), 22, UiTheme.WithAlpha(theme.TextPrimary, eased), bold: true);
        _fonts.DrawText(
            "Clique duas vezes para abrir pastas ou importar • Arquivos recentes aparecem primeiro",
            new Vector2(modal.X + pad, headerY + 28f),
            13,
            UiTheme.WithAlpha(theme.TextMuted, eased));

        // Close button
        Rectangle closeBtn = new(modal.X + modal.Width - pad - 38f, headerY, 38f, 38f);
        if (UiPrimitives.DrawButton(closeBtn, "X", _fonts, theme, fontSize: 15, alpha: eased, audio: _audio, interactable: !_justOpened))
        {
            CloseBrowser();
            return;
        }

        // Filter pills row
        float filterY = headerY + 54f;
        (ImportBrowserFilter Mode, string Label)[] filters =
        [
            (ImportBrowserFilter.AllSupported, "Todos (.mp3 / .osz / .osk)"),
            (ImportBrowserFilter.AudioMp3, "Músicas (.mp3)"),
            (ImportBrowserFilter.OsuMaps, "Mapas osu! (.osz / .osu)"),
            (ImportBrowserFilter.OsuSkins, "Skins osu! (.osk / pasta)")
        ];

        float fx = modal.X + pad;
        for (int i = 0; i < filters.Length; i++)
        {
            var fItem = filters[i];
            float pillW = _fonts.MeasureText(fItem.Label, 13, bold: true).X + 26f;
            Rectangle pillRect = new(fx, filterY, pillW, 34f);
            if (UiPrimitives.DrawButton(
                    pillRect,
                    fItem.Label,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: _filter == fItem.Mode,
                    audio: _audio,
                    fontSize: 13,
                    alpha: eased,
                    interactable: !_justOpened))
            {
                _filter = fItem.Mode;
                ApplySearchAndFilter();
            }
            fx += pillW + 8f;
        }

        // Main split body: Left Quick-Access Sidebar + Right File List
        float bodyY = filterY + 46f;
        bool showFocusRow = _getFocusMode is not null && _onFocusModeChanged is not null && _filter is ImportBrowserFilter.AllSupported or ImportBrowserFilter.AudioMp3;
        float focusRowH = showFocusRow ? 46f : 0f;
        float footerH = 60f;
        float bodyH = MathF.Max(160f, modal.Y + modal.Height - footerH - focusRowH - bodyY - 8f);
        float sideW = 220f;
        float splitGap = 14f;

        Rectangle sideRect = new(modal.X + pad, bodyY, sideW, bodyH);
        Rectangle mainRect = new(sideRect.X + sideW + splitGap, bodyY, modal.Width - pad * 2f - sideW - splitGap, bodyH);

        RenderSidebar(sideRect, theme, eased);
        RenderFilePane(mainRect, theme, eased, mouse);

        // Optional MP3 Beatmap Focus Mode selector bar right above footer so user picks Auto / Voz / Melodia / Batida on import!
        if (showFocusRow)
        {
            float rowY = bodyY + bodyH + 8f;
            float rowW = modal.Width - pad * 2f;
            BeatmapFocusMode currentFocus = _getFocusMode!();

            _fonts.DrawText(
                "MARCADOR MP3:",
                new Vector2(modal.X + pad, rowY + 11f),
                12,
                UiTheme.WithAlpha(theme.TextMuted, eased),
                bold: true);

            float startX = modal.X + pad + 118f;
            float availW = MathF.Max(220f, rowW - 118f);
            const float fGap = 8f;
            float btnW = (availW - fGap * 3f) / 4f;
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
                Rectangle mr = new(startX + m * (btnW + fGap), rowY + 3f, btnW, 32f);
                if (UiPrimitives.DrawButton(
                        mr,
                        mk.Label,
                        _fonts,
                        theme,
                        isSelected: currentFocus == mk.Mode,
                        accentOverride: mk.Accent,
                        audio: _audio,
                        fontSize: 12,
                        alpha: eased,
                        interactable: !_justOpened))
                {
                    _onFocusModeChanged!(mk.Mode);
                }
            }
        }

        // Footer bar: Selected file info + Cancel / Import CTA
        float footerY = modal.Y + modal.Height - footerH + 4f;
        Raylib.DrawLineEx(
            new Vector2(modal.X + pad, footerY - 8f),
            new Vector2(modal.X + modal.Width - pad, footerY - 8f),
            1f,
            UiTheme.WithAlpha(theme.PanelBorder, 0.45f * eased));

        BrowserEntry? selected = _selectedIndex >= 0 && _selectedIndex < _filteredEntries.Count
            ? _filteredEntries[_selectedIndex]
            : null;

        bool canImportSelected = selected is not null && (!selected.IsDirectory || selected.IsSkinFolder);
        string statusText = selected is null
            ? $"{_filteredEntries.Count} item(ns) nesta pasta"
            : selected.IsDirectory
                ? (selected.IsSkinFolder ? $"Pasta de Skin osu! detectada: {selected.Name}" : $"Pasta: {selected.Name} (duplo clique para abrir)")
                : $"Selecionado: {selected.Name} ({selected.SizeLabel})";

        _fonts.DrawText(
            _fonts.TruncateWithEllipsis(statusText, 14, modal.Width - pad * 2f - 330f, bold: selected is not null),
            new Vector2(modal.X + pad, footerY + 11f),
            14,
            UiTheme.WithAlpha(selected is not null ? theme.TextPrimary : theme.TextMuted, eased),
            bold: selected is not null);

        float importBtnW = 186f;
        float cancelBtnW = 114f;
        Rectangle importBtn = new(modal.X + modal.Width - pad - importBtnW, footerY, importBtnW, 42f);
        Rectangle cancelBtn = new(importBtn.X - 10f - cancelBtnW, footerY, cancelBtnW, 42f);

        if (UiPrimitives.DrawButton(cancelBtn, "Cancelar", _fonts, theme, fontSize: 15, alpha: eased, audio: _audio, interactable: !_justOpened))
        {
            CloseBrowser();
            return;
        }

        string ctaLabel = selected is { IsDirectory: true, IsSkinFolder: true } ? "Importar Skin" : "Importar";
        if (UiPrimitives.DrawButton(
                importBtn,
                ctaLabel,
                _fonts,
                theme,
                isPrimary: true,
                fontSize: 15,
                enabled: canImportSelected,
                alpha: eased,
                audio: _audio,
                interactable: !_justOpened) && canImportSelected && selected is not null)
        {
            SelectAndFinish(selected.FullPath);
        }
    }

    private void RenderSidebar(Rectangle rect, UiTheme theme, float alpha)
    {
        float round = UiPrimitives.ComputeRoundness(rect, 12f);
        Color sideBg = theme.IsLightMode
            ? new Color((byte)15, (byte)23, (byte)42, (byte)(12 * alpha))
            : new Color((byte)0, (byte)0, (byte)0, (byte)(72 * alpha));
        Raylib.DrawRectangleRounded(rect, round, 8, sideBg);
        Raylib.DrawRectangleRoundedLinesEx(rect, round, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.35f * alpha));

        float y = rect.Y + 12f;
        _fonts.DrawText("ACESSO RÁPIDO", new Vector2(rect.X + 14f, y), 11, UiTheme.WithAlpha(theme.TextMuted, alpha), bold: true);
        y += 22f;

        float btnW = rect.Width - 16f;
        for (int i = 0; i < _quickPlaces.Count; i++)
        {
            if (y + 34f > rect.Y + rect.Height - 8f)
                break;

            QuickPlace place = _quickPlaces[i];
            bool active = string.Equals(
                _currentDirectory.TrimEnd('\\', '/'),
                place.Path.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

            Rectangle row = new(rect.X + 8f, y, btnW, 34f);
            if (UiPrimitives.DrawButton(
                    row,
                    place.Label,
                    _fonts,
                    theme,
                    isPrimary: false,
                    isSelected: active,
                    audio: _audio,
                    fontSize: 13,
                    alpha: alpha,
                    interactable: !_justOpened))
            {
                NavigateTo(place.Path);
            }
            y += 38f;
        }
    }

    private void RenderFilePane(Rectangle rect, UiTheme theme, float alpha, Vector2 mouse)
    {
        // Top navigation bar: Up button + Path pill + Search box
        float barH = 38f;
        float upW = 86f;
        float searchW = Math.Clamp(rect.Width * 0.30f, 170f, 260f);
        float gap = 8f;

        Rectangle upBtn = new(rect.X, rect.Y, upW, barH);
        Rectangle searchRect = new(rect.X + rect.Width - searchW, rect.Y, searchW, barH);
        Rectangle pathRect = new(upBtn.X + upW + gap, rect.Y, MathF.Max(120f, searchRect.X - (upBtn.X + upW + gap) - gap), barH);

        bool canGoUp = Directory.GetParent(_currentDirectory) is not null;
        if (UiPrimitives.DrawButton(upBtn, "^ Subir", _fonts, theme, fontSize: 13, enabled: canGoUp, alpha: alpha, audio: _audio, interactable: !_justOpened))
            NavigateUp();

        // Path breadcrumb box
        float pathRound = UiPrimitives.ComputeRoundness(pathRect, 9f);
        Color pathFill = theme.IsLightMode
            ? new Color((byte)255, (byte)255, (byte)255, (byte)(210 * alpha))
            : new Color((byte)8, (byte)12, (byte)22, (byte)(185 * alpha));
        Raylib.DrawRectangleRounded(pathRect, pathRound, 8, pathFill);
        Raylib.DrawRectangleRoundedLinesEx(pathRect, pathRound, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.45f * alpha));

        string displayPath = TruncatePathMiddle(_currentDirectory, pathRect.Width - 22f);
        _fonts.DrawText(displayPath, new Vector2(pathRect.X + 12f, pathRect.Y + 10f), 13, UiTheme.WithAlpha(theme.TextPrimary, alpha));

        // Search input box
        if (!_justOpened && Raylib.IsMouseButtonPressed(MouseButton.Left))
            _searchFocused = Raylib.CheckCollisionPointRec(mouse, searchRect);

        float searchRound = UiPrimitives.ComputeRoundness(searchRect, 9f);
        Raylib.DrawRectangleRounded(searchRect, searchRound, 8, pathFill);
        Raylib.DrawRectangleRoundedLinesEx(
            searchRect,
            searchRound,
            8,
            _searchFocused ? 1.6f : 1f,
            UiTheme.WithAlpha(_searchFocused ? theme.PrimaryAccent : theme.PanelBorder, (_searchFocused ? 0.95f : 0.45f) * alpha));

        string searchDisplay = string.IsNullOrEmpty(_searchQuery)
            ? "Filtrar pasta..."
            : _fonts.TruncateWithEllipsis(_searchQuery, 13, searchRect.Width - 24f);
        Color searchCol = string.IsNullOrEmpty(_searchQuery) ? theme.TextMuted : theme.TextPrimary;
        _fonts.DrawText(searchDisplay, new Vector2(searchRect.X + 12f, searchRect.Y + 10f), 13, UiTheme.WithAlpha(searchCol, alpha));

        if (_searchFocused && ((int)(_clockSec * 2.2) & 1) == 0)
        {
            float caretX = searchRect.X + 12f + (string.IsNullOrEmpty(_searchQuery) ? 0f : _fonts.MeasureText(searchDisplay, 13).X + 2f);
            Raylib.DrawRectangle((int)caretX, (int)(searchRect.Y + 9f), 2, 20, UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
        }

        // Scrollable list container
        Rectangle listRect = new(rect.X, rect.Y + barH + 10f, rect.Width, MathF.Max(120f, rect.Height - barH - 10f));
        float listRound = UiPrimitives.ComputeRoundness(listRect, 12f);
        Color listBg = theme.IsLightMode
            ? new Color((byte)15, (byte)23, (byte)42, (byte)(10 * alpha))
            : new Color((byte)0, (byte)0, (byte)0, (byte)(78 * alpha));
        Raylib.DrawRectangleRounded(listRect, listRound, 8, listBg);
        Raylib.DrawRectangleRoundedLinesEx(listRect, listRound, 8, 1f, UiTheme.WithAlpha(theme.PanelBorder, 0.35f * alpha));

        if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _fonts.DrawTextCentered(
                _errorMessage,
                new Vector2(listRect.X + listRect.Width * 0.5f, listRect.Y + listRect.Height * 0.5f),
                15,
                UiTheme.WithAlpha(theme.HardColor, alpha),
                bold: true);
            return;
        }

        if (_filteredEntries.Count == 0)
        {
            _fonts.DrawTextCentered(
                "Nenhum arquivo .mp3, .osz, .osu ou .osk encontrado nesta pasta.",
                new Vector2(listRect.X + listRect.Width * 0.5f, listRect.Y + listRect.Height * 0.5f - 10f),
                15,
                UiTheme.WithAlpha(theme.TextMuted, alpha),
                bold: true);
            _fonts.DrawTextCentered(
                "Use o menu Acesso Rápido à esquerda ou mude o filtro acima.",
                new Vector2(listRect.X + listRect.Width * 0.5f, listRect.Y + listRect.Height * 0.5f + 16f),
                13,
                UiTheme.WithAlpha(theme.TextMuted, 0.78f * alpha));
            return;
        }

        float totalContentH = _filteredEntries.Count * (RowHeight + RowGap) + 12f;
        float maxScroll = MathF.Max(0f, totalContentH - listRect.Height);
        if (Raylib.CheckCollisionPointRec(mouse, listRect))
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (MathF.Abs(wheel) > 0.01f)
                _targetScrollOffset = Math.Clamp(_targetScrollOffset - wheel * 64f, 0f, maxScroll);
        }
        _targetScrollOffset = Math.Clamp(_targetScrollOffset, 0f, maxScroll);
        _scrollOffset = Math.Clamp(_scrollOffset, 0f, maxScroll);

        Raylib.BeginScissorMode(
            (int)MathF.Floor(listRect.X + 2f),
            (int)MathF.Floor(listRect.Y + 2f),
            Math.Max(1, (int)MathF.Ceiling(listRect.Width - 4f)),
            Math.Max(1, (int)MathF.Ceiling(listRect.Height - 4f)));

        float rowW = listRect.Width - (maxScroll > 2f ? 26f : 16f);
        float startY = listRect.Y + 8f - _scrollOffset;
        bool mouseInList = !_justOpened && Raylib.CheckCollisionPointRec(mouse, listRect);

        for (int i = 0; i < _filteredEntries.Count; i++)
        {
            float ry = startY + i * (RowHeight + RowGap);
            if (ry + RowHeight < listRect.Y - 4f || ry > listRect.Y + listRect.Height + 4f)
                continue;

            BrowserEntry entry = _filteredEntries[i];
            Rectangle rowRect = new(listRect.X + 8f, ry, rowW, RowHeight);
            bool hovered = mouseInList && Raylib.CheckCollisionPointRec(mouse, rowRect);
            bool selected = i == _selectedIndex;

            // Optional 1-click "Importar Skin" button on folders that contain skin.ini
            Rectangle quickSkinBtn = new(rowRect.X + rowRect.Width - 134f, rowRect.Y + 7f, 124f, RowHeight - 14f);
            bool clickedQuickSkin = false;
            if (entry.IsDirectory && entry.IsSkinFolder)
            {
                clickedQuickSkin = UiPrimitives.DrawButton(
                    quickSkinBtn,
                    "Importar Skin",
                    _fonts,
                    theme,
                    isPrimary: true,
                    fontSize: 12,
                    alpha: alpha,
                    audio: _audio,
                    interactable: mouseInList);
                if (clickedQuickSkin)
                {
                    SelectAndFinish(entry.FullPath);
                    Raylib.EndScissorMode();
                    return;
                }
            }

            // Row background
            Color rowFill = selected
                ? UiTheme.WithAlpha(theme.PrimaryAccent, (theme.IsLightMode ? 0.18f : 0.24f) * alpha)
                : hovered
                    ? UiTheme.WithAlpha(theme.TextPrimary, (theme.IsLightMode ? 0.07f : 0.08f) * alpha)
                    : UiTheme.WithAlpha(theme.PanelFill, (theme.IsLightMode ? 0.25f : 0.18f) * alpha);

            float rowRound = UiPrimitives.ComputeRoundness(rowRect, 9f);
            Raylib.DrawRectangleRounded(rowRect, rowRound, 6, rowFill);

            if (selected)
            {
                Raylib.DrawRectangleRounded(new Rectangle(rowRect.X + 2f, rowRect.Y + 7f, 3.5f, rowRect.Height - 14f), 0.5f, 4, UiTheme.WithAlpha(theme.PrimaryAccent, alpha));
                Raylib.DrawRectangleRoundedLinesEx(rowRect, rowRound, 6, 1.2f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.72f * alpha));
            }

            // Format pill badge on left
            Color badgeCol = GetBadgeColor(entry, theme);
            Rectangle badgeRect = new(rowRect.X + 12f, rowRect.Y + 10f, 66f, 26f);
            float badgeRound = UiPrimitives.ComputeRoundness(badgeRect, 7f);
            Raylib.DrawRectangleRounded(badgeRect, badgeRound, 6, UiTheme.WithAlpha(badgeCol, (theme.IsLightMode ? 0.18f : 0.24f) * alpha));
            Raylib.DrawRectangleRoundedLinesEx(badgeRect, badgeRound, 6, 1f, UiTheme.WithAlpha(badgeCol, 0.65f * alpha));
            _fonts.DrawTextCentered(
                entry.TypeBadge,
                new Vector2(badgeRect.X + badgeRect.Width * 0.5f, badgeRect.Y + badgeRect.Height * 0.5f),
                11,
                UiTheme.WithAlpha(theme.IsLightMode ? theme.TextPrimary : badgeCol, alpha),
                bold: true);

            // File / folder name
            float rightReserve = entry.IsDirectory && entry.IsSkinFolder ? 150f : 170f;
            float nameX = badgeRect.X + badgeRect.Width + 12f;
            float nameMaxW = MathF.Max(80f, rowRect.Width - (nameX - rowRect.X) - rightReserve);
            string safeName = _fonts.TruncateWithEllipsis(entry.Name, 14, nameMaxW, bold: selected || entry.IsDirectory);
            _fonts.DrawText(
                safeName,
                new Vector2(nameX, rowRect.Y + 13f),
                14,
                UiTheme.WithAlpha(theme.TextPrimary, alpha),
                bold: selected || entry.IsDirectory);

            // Right metadata (size + date)
            if (!entry.IsDirectory)
            {
                _fonts.DrawTextRight(
                    $"{entry.SizeLabel}  •  {entry.DateLabel}",
                    new Vector2(rowRect.X + rowRect.Width - 14f, rowRect.Y + 14f),
                    12,
                    UiTheme.WithAlpha(theme.TextMuted, alpha));
            }
            else if (!entry.IsSkinFolder)
            {
                _fonts.DrawTextRight(
                    "Abrir  >",
                    new Vector2(rowRect.X + rowRect.Width - 14f, rowRect.Y + 14f),
                    12,
                    UiTheme.WithAlpha(theme.TextMuted, 0.8f * alpha));
            }

            // Click & double-click handling
            bool overQuickSkin = entry.IsDirectory && entry.IsSkinFolder && Raylib.CheckCollisionPointRec(mouse, quickSkinBtn);
            if (hovered && !overQuickSkin && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                bool isDoubleClick = i == _lastClickedIndex && (_clockSec - _lastClickTimeSec) <= DoubleClickWindowSec;
                _selectedIndex = i;
                _lastClickedIndex = i;
                _lastClickTimeSec = _clockSec;

                if (isDoubleClick)
                {
                    ActivateEntry(entry);
                    Raylib.EndScissorMode();
                    return;
                }

                _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover, 0.65f);
            }
        }

        Raylib.EndScissorMode();

        // Scrollbar
        if (maxScroll > 2f)
        {
            float trackH = listRect.Height - 16f;
            float thumbH = Math.Clamp((listRect.Height / totalContentH) * trackH, 30f, trackH);
            float thumbY = listRect.Y + 8f + (_scrollOffset / maxScroll) * (trackH - thumbH);
            float trackX = listRect.X + listRect.Width - 10f;
            Raylib.DrawRectangleRounded(new Rectangle(trackX, listRect.Y + 8f, 5f, trackH), 0.5f, 4, UiTheme.WithAlpha(theme.PanelBorder, 0.25f * alpha));
            Raylib.DrawRectangleRounded(new Rectangle(trackX, thumbY, 5f, thumbH), 0.5f, 4, UiTheme.WithAlpha(theme.PrimaryAccent, 0.88f * alpha));
        }
    }

    private void ActivateEntry(BrowserEntry entry)
    {
        if (entry.IsDirectory)
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit, 0.7f);
            NavigateTo(entry.FullPath);
        }
        else
        {
            SelectAndFinish(entry.FullPath);
        }
    }

    private void SelectAndFinish(string path)
    {
        _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
        Action<string>? callback = _onFileSelected;
        CloseBrowser();
        callback?.Invoke(path);
    }

    private void CloseBrowser()
    {
        Action? onClosed = _onClosed;
        _onClosed = null;
        _onFileSelected = null;
        onClosed?.Invoke();
    }

    private void NavigateTo(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
            return;

        _currentDirectory = Path.GetFullPath(dirPath);
        _searchQuery = string.Empty;
        _selectedIndex = -1;
        _lastClickedIndex = -1;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
        RefreshDirectoryEntries();
    }

    private void NavigateUp()
    {
        DirectoryInfo? parent = Directory.GetParent(_currentDirectory);
        if (parent is not null && parent.Exists)
            NavigateTo(parent.FullName);
    }

    private void RefreshDirectoryEntries()
    {
        _allEntries.Clear();
        _errorMessage = string.Empty;

        try
        {
            var dirInfo = new DirectoryInfo(_currentDirectory);
            if (!dirInfo.Exists)
            {
                _errorMessage = "Pasta não encontrada.";
                ApplySearchAndFilter();
                return;
            }

            // Subdirectories (sorted alphabetically, skin folders flagged)
            var dirs = new List<BrowserEntry>();
            foreach (DirectoryInfo sub in dirInfo.EnumerateDirectories())
            {
                if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    continue;

                bool hasSkinIni = false;
                try { hasSkinIni = File.Exists(Path.Combine(sub.FullName, "skin.ini")); } catch { }

                dirs.Add(new BrowserEntry(
                    sub.Name,
                    sub.FullName,
                    IsDirectory: true,
                    IsSkinFolder: hasSkinIni,
                    TypeBadge: hasSkinIni ? "SKIN" : "PASTA",
                    Extension: string.Empty,
                    SizeLabel: string.Empty,
                    DateLabel: string.Empty,
                    LastWriteUtc: sub.LastWriteTimeUtc));
            }
            dirs.Sort(static (a, b) =>
            {
                int skinCmp = b.IsSkinFolder.CompareTo(a.IsSkinFolder);
                return skinCmp != 0 ? skinCmp : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });

            // Supported files sorted newest-first so freshly downloaded .mp3/.osz/.osk appear right on top!
            var files = new List<BrowserEntry>();
            foreach (FileInfo file in dirInfo.EnumerateFiles())
            {
                if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    continue;

                string ext = file.Extension.ToLowerInvariant();
                bool isSkinIni = file.Name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase);
                if (ext is not (".mp3" or ".osz" or ".osu" or ".osk") && !isSkinIni)
                    continue;

                string badge = isSkinIni ? "SKIN"
                    : ext == ".mp3" ? "MP3"
                    : ext == ".osz" ? "OSZ"
                    : ext == ".osu" ? "OSU"
                    : "OSK";

                files.Add(new BrowserEntry(
                    file.Name,
                    file.FullName,
                    IsDirectory: false,
                    IsSkinFolder: false,
                    TypeBadge: badge,
                    Extension: isSkinIni ? ".ini" : ext,
                    SizeLabel: FormatBytes(file.Length),
                    DateLabel: FormatShortDate(file.LastWriteTime),
                    LastWriteUtc: file.LastWriteTimeUtc));
            }
            files.Sort(static (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc));

            // Show matching files FIRST (newest downloads immediately visible at top!), then folders below
            _allEntries.AddRange(files);
            _allEntries.AddRange(dirs);
        }
        catch (UnauthorizedAccessException)
        {
            _errorMessage = "Sem permissão para ler esta pasta.";
        }
        catch (Exception ex)
        {
            _errorMessage = $"Erro ao abrir pasta: {ex.Message}";
        }

        ApplySearchAndFilter();
    }

    private void ApplySearchAndFilter()
    {
        _filteredEntries.Clear();
        string q = _searchQuery.Trim();

        for (int i = 0; i < _allEntries.Count; i++)
        {
            BrowserEntry e = _allEntries[i];
            if (!string.IsNullOrEmpty(q) && !e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!e.IsDirectory)
            {
                bool matchesFilter = _filter switch
                {
                    ImportBrowserFilter.AudioMp3 => e.Extension == ".mp3",
                    ImportBrowserFilter.OsuMaps => e.Extension is ".osz" or ".osu",
                    ImportBrowserFilter.OsuSkins => e.Extension is ".osk" or ".ini",
                    _ => true
                };
                if (!matchesFilter)
                    continue;
            }

            _filteredEntries.Add(e);
        }

        if (_selectedIndex >= _filteredEntries.Count)
            _selectedIndex = _filteredEntries.Count - 1;
        _scrollOffset = 0f;
        _targetScrollOffset = 0f;
    }

    private void HandleSearchTyping()
    {
        bool changed = false;
        int ch = Raylib.GetCharPressed();
        while (ch > 0)
        {
            if (ch >= 32 && _searchQuery.Length < 48)
            {
                _searchQuery += (char)ch;
                changed = true;
            }
            ch = Raylib.GetCharPressed();
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && _searchQuery.Length > 0)
        {
            _searchQuery = _searchQuery[..^1];
            changed = true;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Enter))
            _searchFocused = false;

        if (changed)
            ApplySearchAndFilter();
    }

    private void EnsureSelectedVisible()
    {
        if (_selectedIndex < 0)
            return;

        float rowTop = _selectedIndex * (RowHeight + RowGap);
        if (rowTop < _targetScrollOffset)
            _targetScrollOffset = rowTop;
        else if (rowTop > _targetScrollOffset + 320f)
            _targetScrollOffset = MathF.Max(0f, rowTop - 320f);
    }

    private void BuildQuickPlaces()
    {
        _quickPlaces.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string label, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;
            string full = Path.GetFullPath(path);
            if (seen.Add(full))
                _quickPlaces.Add(new QuickPlace(label, full));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TryAdd("Downloads", Path.Combine(userProfile, "Downloads"));
        TryAdd("Área de Trabalho", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAdd("Músicas", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        TryAdd("Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        TryAdd("Pasta do Jogo", AppContext.BaseDirectory);

        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.IsReady)
                    TryAdd($"Disco ({drive.Name.TrimEnd('\\')})", drive.RootDirectory.FullName);
            }
        }
        catch
        {
            // Ignore drive enumeration failures.
        }
    }

    private string ResolveInitialDirectory()
    {
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads))
            return downloads;

        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(music))
            return music;

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(desktop))
            return desktop;

        return AppContext.BaseDirectory;
    }

    private string TruncatePathMiddle(string path, float maxWidth)
    {
        if (_fonts.MeasureText(path, 13).X <= maxWidth)
            return path;

        string[] parts = path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2)
            return _fonts.TruncateWithEllipsis(path, 13, maxWidth);

        string candidate = $"{parts[0]}\\...\\{parts[^2]}\\{parts[^1]}";
        return _fonts.TruncateWithEllipsis(candidate, 13, maxWidth);
    }

    private static Color GetBadgeColor(BrowserEntry entry, UiTheme theme)
    {
        if (entry.IsSkinFolder || entry.Extension is ".osk" or ".ini")
            return theme.EasyColor;
        if (entry.IsDirectory)
            return theme.TextMuted;
        if (entry.Extension == ".mp3")
            return theme.PrimaryAccent;
        return theme.SecondaryAccent;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private static string FormatShortDate(DateTime localTime)
    {
        if (localTime.Date == DateTime.Today)
            return $"Hoje {localTime:HH:mm}";
        return localTime.ToString("dd/MM/yy", CultureInfo.InvariantCulture);
    }

    private readonly record struct QuickPlace(string Label, string Path);

    private sealed record BrowserEntry(
        string Name,
        string FullPath,
        bool IsDirectory,
        bool IsSkinFolder,
        string TypeBadge,
        string Extension,
        string SizeLabel,
        string DateLabel,
        DateTime LastWriteUtc);
}
