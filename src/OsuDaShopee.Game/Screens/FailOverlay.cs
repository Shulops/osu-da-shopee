using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

public enum FailAction
{
    None,
    Retry,
    Quit
}

/// <summary>
/// Dramatic theme-adapted fail modal displaying progress reached and Retry / Quit options.
/// </summary>
public sealed class FailOverlay
{
    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;

    private readonly bool[] _hovered = new bool[2];
    private Vector2 _lastMousePos;
    private bool _hasLastMousePos;
    private bool _keyboardNavActive;
    private int _selectedIndex;
    private double _openAnimSec;
    private string _songTitle = string.Empty;
    private DifficultyPreset _difficulty;
    private double _progress01;
    private int _maxCombo;
    private double _accuracy;

    public FailOverlay(ThemeManager themes, FontManager fonts, AudioEngine audio)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);

        _themes = themes;
        _fonts = fonts;
        _audio = audio;
    }

    public void Reset(string songTitle, DifficultyPreset difficulty, double progress01, int maxCombo, double accuracy)
    {
        _songTitle = songTitle ?? string.Empty;
        _difficulty = difficulty;
        _progress01 = Math.Clamp(double.IsFinite(progress01) ? progress01 : 0.0, 0.0, 1.0);
        _maxCombo = Math.Max(0, maxCombo);
        _accuracy = double.IsFinite(accuracy) ? Math.Clamp(accuracy, 0.0, 100.0) : 0.0;
        _openAnimSec = 0.0;
        _selectedIndex = 0;
        _keyboardNavActive = false;
        _hasLastMousePos = false;
        Array.Clear(_hovered);
    }

    public FailAction Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _openAnimSec += safeDt;

        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return FailAction.Quit;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Down) || Raylib.IsKeyPressed(KeyboardKey.Up) ||
            Raylib.IsKeyPressed(KeyboardKey.W) || Raylib.IsKeyPressed(KeyboardKey.S))
        {
            _selectedIndex = 1 - _selectedIndex;
            _keyboardNavActive = true;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.Space))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return _selectedIndex == 0 ? FailAction.Retry : FailAction.Quit;
        }

        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        ComputeLayout(screenW, screenH, out _, out Rectangle b0, out Rectangle b1);
        Vector2 mouse = Raylib.GetMousePosition();
        bool mouseMoved = ScreenUiHelper.TrackMouseMovement(mouse, ref _lastMousePos, ref _hasLastMousePos);

        if (ScreenUiHelper.UpdateButtonInput(b0, mouse, _audio, ref _hovered[0]))
            return FailAction.Retry;
        if (ScreenUiHelper.UpdateButtonInput(b1, mouse, _audio, ref _hovered[1]))
            return FailAction.Quit;

        if (mouseMoved)
        {
            _keyboardNavActive = false;
            if (_hovered[0])
                _selectedIndex = 0;
            else if (_hovered[1])
                _selectedIndex = 1;
        }

        return FailAction.None;
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float anim = (float)Math.Clamp(_openAnimSec / 0.24, 0.0, 1.0);
        float eased = 1f - (1f - anim) * (1f - anim) * (1f - anim);

        Color dangerAccent = theme.IsLightMode
            ? new Color(185, 28, 28, 255)
            : new Color(244, 63, 94, 255);

        Color backdrop = theme.IsLightMode
            ? new Color((byte)242, (byte)225, (byte)229, (byte)(200 * eased))
            : new Color((byte)26, (byte)6, (byte)12, (byte)(196 * eased));
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        ComputeLayout(screenW, screenH, out Rectangle card, out Rectangle b0, out Rectangle b1);
        float dy = (1f - eased) * 18f;
        Rectangle animCard = new(card.X, card.Y + dy, card.Width, card.Height);

        ScreenUiHelper.DrawGlassPanel(animCard, 0.06f, theme, eased, borderOverride: UiTheme.WithAlpha(dangerAccent, 0.85f));

        float barW = Math.Min(190f, animCard.Width * 0.48f);
        Raylib.DrawRectangleRounded(
            new Rectangle(animCard.X + (animCard.Width - barW) * 0.5f, animCard.Y + 14f, barW, 4f),
            0.5f,
            4,
            UiTheme.WithAlpha(dangerAccent, eased));

        _fonts.DrawTextCentered(
            "FALHOU",
            new Vector2(animCard.X + animCard.Width * 0.5f, animCard.Y + 52f),
            40,
            UiTheme.WithAlpha(dangerAccent, eased),
            bold: true);

        string safeTitle = _fonts.TruncateWithEllipsis(_songTitle, 17, animCard.Width - 64f);
        _fonts.DrawTextCentered(
            $"{safeTitle}  ·  {ScreenUiHelper.GetDifficultyDisplayName(_difficulty)}",
            new Vector2(animCard.X + animCard.Width * 0.5f, animCard.Y + 94f),
            16,
            UiTheme.WithAlpha(theme.TextMuted, eased));

        // Progress badge
        Rectangle statBox = new(animCard.X + 32f, animCard.Y + 120f, animCard.Width - 64f, 64f);
        Raylib.DrawRectangleRounded(
            statBox,
            0.25f,
            8,
            UiTheme.WithAlpha(theme.BackgroundBase, theme.IsLightMode ? 0.55f * eased : 0.48f * eased));
        Raylib.DrawRectangleRoundedLinesEx(statBox, 0.25f, 8, 1f, UiTheme.WithAlpha(dangerAccent, 0.42f * eased));

        int pct = (int)Math.Round(_progress01 * 100.0);
        _fonts.DrawTextCentered(
            $"Progresso: {pct}%   ·   Combo Máx: {_maxCombo}x   ·   {_accuracy:F1}%",
            new Vector2(statBox.X + statBox.Width * 0.5f, statBox.Y + 24f),
            16,
            UiTheme.WithAlpha(theme.TextPrimary, eased),
            bold: true);

        float barMargin = 16f;
        float barFillW = (statBox.Width - barMargin * 2f) * (float)_progress01;
        Raylib.DrawRectangleRounded(
            new Rectangle(statBox.X + barMargin, statBox.Y + 46f, statBox.Width - barMargin * 2f, 6f),
            0.5f,
            4,
            UiTheme.WithAlpha(theme.TextMuted, 0.25f * eased));
        if (barFillW > 2f)
        {
            Raylib.DrawRectangleRounded(
                new Rectangle(statBox.X + barMargin, statBox.Y + 46f, barFillW, 6f),
                0.5f,
                4,
                UiTheme.WithAlpha(dangerAccent, eased));
        }

        ScreenUiHelper.DrawButtonVisual(
            new Rectangle(b0.X, b0.Y + dy, b0.Width, b0.Height),
            "Tentar Novamente",
            _fonts,
            theme,
            !_keyboardNavActive && _hovered[0],
            isPrimary: false,
            isDanger: true,
            _keyboardNavActive && _selectedIndex == 0,
            eased);

        ScreenUiHelper.DrawButtonVisual(
            new Rectangle(b1.X, b1.Y + dy, b1.Width, b1.Height),
            "Voltar às Músicas",
            _fonts,
            theme,
            !_keyboardNavActive && _hovered[1],
            isPrimary: false,
            isDanger: false,
            _keyboardNavActive && _selectedIndex == 1,
            eased);
    }

    private static void ComputeLayout(
        int screenW,
        int screenH,
        out Rectangle card,
        out Rectangle b0,
        out Rectangle b1)
    {
        float cardW = Math.Clamp(screenW * 0.36f, 360f, 460f);
        float cardH = 356f;
        float cardX = (screenW - cardW) * 0.5f;
        float cardY = (screenH - cardH) * 0.5f;
        card = new Rectangle(cardX, cardY, cardW, cardH);

        float btnW = cardW - 64f;
        float btnH = 52f;
        float btnX = cardX + 32f;
        b0 = new Rectangle(btnX, cardY + 206f, btnW, btnH);
        b1 = new Rectangle(btnX, cardY + 272f, btnW, btnH);
    }
}
