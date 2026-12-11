using System.Numerics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

public enum PauseAction
{
    None,
    Resume,
    Retry,
    Settings,
    Quit
}

/// <summary>
/// Dimmed glass pause overlay rendered over frozen gameplay with Resume, Retry, Settings, and Quit actions.
/// </summary>
public sealed class PauseOverlay
{
    private readonly ThemeManager _themes;
    private readonly FontManager _fonts;
    private readonly AudioEngine _audio;
    private readonly UserSettings _settings;

    private readonly bool[] _hovered = new bool[4];
    private Vector2 _lastMousePos;
    private bool _hasLastMousePos;
    private bool _keyboardNavActive;
    private int _selectedIndex;
    private double _openAnimSec;
    private string _songTitle = string.Empty;
    private DifficultyPreset _difficulty;
    private double _progress01;

    public PauseOverlay(ThemeManager themes, FontManager fonts, AudioEngine audio, UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(settings);

        _themes = themes;
        _fonts = fonts;
        _audio = audio;
        _settings = settings;
    }

    public void Reset(string songTitle, DifficultyPreset difficulty, double progress01)
    {
        _songTitle = songTitle ?? string.Empty;
        _difficulty = difficulty;
        _progress01 = Math.Clamp(double.IsFinite(progress01) ? progress01 : 0.0, 0.0, 1.0);
        _openAnimSec = 0.0;
        _selectedIndex = 0;
        _keyboardNavActive = false;
        _hasLastMousePos = false;
        Array.Clear(_hovered);
    }

    public PauseAction Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;
        _openAnimSec += safeDt;

        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl);
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.O))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return PauseAction.Settings;
        }

        KeyboardKey pauseKey = _settings.PauseKey > 0 ? (KeyboardKey)_settings.PauseKey : KeyboardKey.Escape;
        if (Raylib.IsKeyPressed(pauseKey) || (pauseKey != KeyboardKey.Escape && Raylib.IsKeyPressed(KeyboardKey.Escape)))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return PauseAction.Resume;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Down) || Raylib.IsKeyPressed(KeyboardKey.S))
        {
            _selectedIndex = (_selectedIndex + 1) % 4;
            _keyboardNavActive = true;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        }
        else if (Raylib.IsKeyPressed(KeyboardKey.Up) || Raylib.IsKeyPressed(KeyboardKey.W))
        {
            _selectedIndex = (_selectedIndex + 3) % 4;
            _keyboardNavActive = true;
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHover);
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.Space))
        {
            _audio.Mixer.TriggerHitsound(SoundEffectId.MenuHit);
            return IndexToAction(_selectedIndex);
        }

        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());
        ComputeLayout(screenW, screenH, out _, out Rectangle b0, out Rectangle b1, out Rectangle b2, out Rectangle b3);
        Vector2 mouse = Raylib.GetMousePosition();
        bool mouseMoved = ScreenUiHelper.TrackMouseMovement(mouse, ref _lastMousePos, ref _hasLastMousePos);

        if (ScreenUiHelper.UpdateButtonInput(b0, mouse, _audio, ref _hovered[0]))
            return PauseAction.Resume;
        if (ScreenUiHelper.UpdateButtonInput(b1, mouse, _audio, ref _hovered[1]))
            return PauseAction.Retry;
        if (ScreenUiHelper.UpdateButtonInput(b2, mouse, _audio, ref _hovered[2]))
            return PauseAction.Settings;
        if (ScreenUiHelper.UpdateButtonInput(b3, mouse, _audio, ref _hovered[3]))
            return PauseAction.Quit;

        if (mouseMoved)
        {
            _keyboardNavActive = false;
            for (int i = 0; i < 4; i++)
            {
                if (_hovered[i])
                    _selectedIndex = i;
            }
        }

        return PauseAction.None;
    }

    public void Render()
    {
        UiTheme theme = _themes.Current;
        int screenW = Math.Max(1, Raylib.GetScreenWidth());
        int screenH = Math.Max(1, Raylib.GetScreenHeight());

        float anim = (float)Math.Clamp(_openAnimSec / 0.16, 0.0, 1.0);
        float eased = 1f - (1f - anim) * (1f - anim) * (1f - anim);

        Color backdrop = theme.IsLightMode
            ? new Color((byte)236, (byte)240, (byte)248, (byte)(185 * eased))
            : new Color((byte)4, (byte)7, (byte)14, (byte)(180 * eased));
        Raylib.DrawRectangle(0, 0, screenW, screenH, backdrop);

        ComputeLayout(screenW, screenH, out Rectangle card, out Rectangle b0, out Rectangle b1, out Rectangle b2, out Rectangle b3);
        float scaleOffset = (1f - eased) * 14f;
        Rectangle animCard = new(card.X, card.Y + scaleOffset, card.Width, card.Height);

        ScreenUiHelper.DrawGlassPanel(animCard, 0.06f, theme, eased);

        Color diffColor = ScreenUiHelper.GetDifficultyColor(_difficulty, theme);
        float barW = Math.Min(160f, animCard.Width * 0.42f);
        Raylib.DrawRectangleRounded(
            new Rectangle(animCard.X + (animCard.Width - barW) * 0.5f, animCard.Y + 14f, barW, 4f),
            0.5f,
            4,
            UiTheme.WithAlpha(theme.PrimaryAccent, eased));

        _fonts.DrawTextCentered(
            "PAUSADO",
            new Vector2(animCard.X + animCard.Width * 0.5f, animCard.Y + 46f),
            34,
            UiTheme.WithAlpha(theme.TextPrimary, eased),
            bold: true);

        string safeTitle = _fonts.TruncateWithEllipsis(_songTitle, 17, animCard.Width - 64f);
        _fonts.DrawTextCentered(
            safeTitle,
            new Vector2(animCard.X + animCard.Width * 0.5f, animCard.Y + 80f),
            17,
            UiTheme.WithAlpha(theme.TextMuted, eased));

        string subInfo = $"{ScreenUiHelper.GetDifficultyDisplayName(_difficulty)}  ·  {(int)Math.Round(_progress01 * 100.0)}% concluído";
        _fonts.DrawTextCentered(
            subInfo,
            new Vector2(animCard.X + animCard.Width * 0.5f, animCard.Y + 104f),
            14,
            UiTheme.WithAlpha(diffColor, eased),
            bold: true);

        ScreenUiHelper.DrawButtonVisual(OffsetRect(b0, scaleOffset), "Continuar", _fonts, theme, !_keyboardNavActive && _hovered[0], isPrimary: true, isDanger: false, _keyboardNavActive && _selectedIndex == 0, eased);
        ScreenUiHelper.DrawButtonVisual(OffsetRect(b1, scaleOffset), "Tentar Novamente", _fonts, theme, !_keyboardNavActive && _hovered[1], isPrimary: false, isDanger: false, _keyboardNavActive && _selectedIndex == 1, eased);
        ScreenUiHelper.DrawButtonVisual(OffsetRect(b2, scaleOffset), "Configurações", _fonts, theme, !_keyboardNavActive && _hovered[2], isPrimary: false, isDanger: false, _keyboardNavActive && _selectedIndex == 2, eased);
        ScreenUiHelper.DrawButtonVisual(OffsetRect(b3, scaleOffset), "Voltar às Músicas", _fonts, theme, !_keyboardNavActive && _hovered[3], isPrimary: false, isDanger: true, _keyboardNavActive && _selectedIndex == 3, eased);
    }

    private static PauseAction IndexToAction(int idx) => idx switch
    {
        0 => PauseAction.Resume,
        1 => PauseAction.Retry,
        2 => PauseAction.Settings,
        3 => PauseAction.Quit,
        _ => PauseAction.None
    };

    private static Rectangle OffsetRect(Rectangle r, float dy) => new(r.X, r.Y + dy, r.Width, r.Height);

    private static void ComputeLayout(
        int screenW,
        int screenH,
        out Rectangle card,
        out Rectangle b0,
        out Rectangle b1,
        out Rectangle b2,
        out Rectangle b3)
    {
        float cardW = Math.Clamp(screenW * 0.34f, 340f, 440f);
        float cardH = Math.Clamp(screenH * 0.64f, 412f, 456f);
        float cardX = (screenW - cardW) * 0.5f;
        float cardY = (screenH - cardH) * 0.5f;
        card = new Rectangle(cardX, cardY, cardW, cardH);

        float btnW = cardW - 64f;
        float btnH = 52f;
        float gap = 14f;
        float startY = cardY + 136f;
        float btnX = cardX + 32f;

        b0 = new Rectangle(btnX, startY, btnW, btnH);
        b1 = new Rectangle(btnX, startY + (btnH + gap), btnW, btnH);
        b2 = new Rectangle(btnX, startY + 2f * (btnH + gap), btnW, btnH);
        b3 = new Rectangle(btnX, startY + 3f * (btnH + gap), btnW, btnH);
    }
}
