using System.Numerics;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Manages the active <see cref="IGameScreen"/> with smooth theme-matched fade transitions
/// plus an optional top-level overlay slot (such as Settings over Song Select or Pause).
/// </summary>
public sealed class ScreenManager
{
    private const double FadeOutDurationSec = 0.14;
    private const double FadeInDurationSec = 0.16;

    private readonly ThemeManager _themes;
    private IGameScreen? _pendingScreen;
    private TransitionPhase _phase = TransitionPhase.Idle;
    private double _phaseElapsedSec;

    public ScreenManager(ThemeManager themes)
    {
        ArgumentNullException.ThrowIfNull(themes);
        _themes = themes;
    }

    public IGameScreen? CurrentScreen { get; private set; }
    public IGameScreen? ActiveOverlay { get; private set; }
    public bool HasOverlay => ActiveOverlay is not null;
    public bool IsTransitioning => _phase != TransitionPhase.Idle;

    public void SetScreenImmediate(IGameScreen screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        CloseOverlay();
        CurrentScreen?.OnExit();
        _pendingScreen = null;
        _phase = TransitionPhase.Idle;
        _phaseElapsedSec = 0.0;

        CurrentScreen = screen;
        CurrentScreen.OnEnter();
    }

    public void TransitionTo(IGameScreen nextScreen)
    {
        ArgumentNullException.ThrowIfNull(nextScreen);

        if (CurrentScreen is null)
        {
            CurrentScreen = nextScreen;
            CurrentScreen.OnEnter();
            _phase = TransitionPhase.FadeIn;
            _phaseElapsedSec = 0.0;
            return;
        }

        _pendingScreen = nextScreen;
        if (_phase != TransitionPhase.FadeOut)
        {
            _phase = TransitionPhase.FadeOut;
            _phaseElapsedSec = 0.0;
        }
    }

    public void OpenOverlay(IGameScreen overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);

        if (ReferenceEquals(ActiveOverlay, overlay))
            return;

        ActiveOverlay?.OnExit();
        ActiveOverlay = overlay;
        ActiveOverlay.OnEnter();
    }

    public void CloseOverlay()
    {
        if (ActiveOverlay is null)
            return;

        IGameScreen closing = ActiveOverlay;
        ActiveOverlay = null;
        closing.OnExit();
    }

    public void Update(double dtSec)
    {
        double safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? Math.Min(dtSec, 0.05) : 0.0;

        if (_phase == TransitionPhase.FadeOut)
        {
            _phaseElapsedSec += safeDt;
            if (_phaseElapsedSec >= FadeOutDurationSec)
            {
                CloseOverlay();
                CurrentScreen?.OnExit();

                CurrentScreen = _pendingScreen;
                _pendingScreen = null;
                CurrentScreen?.OnEnter();

                _phase = TransitionPhase.FadeIn;
                _phaseElapsedSec = 0.0;
            }
            return;
        }

        if (_phase == TransitionPhase.FadeIn)
        {
            _phaseElapsedSec += safeDt;
            if (_phaseElapsedSec >= FadeInDurationSec)
            {
                _phase = TransitionPhase.Idle;
                _phaseElapsedSec = 0.0;
            }
        }

        if (ActiveOverlay is not null)
        {
            ActiveOverlay.Update(safeDt);
            return;
        }

        CurrentScreen?.Update(safeDt);
    }

    public void Render()
    {
        CurrentScreen?.Render();
        ActiveOverlay?.Render();

        if (_phase == TransitionPhase.Idle)
            return;

        float t = _phase == TransitionPhase.FadeOut
            ? (float)Math.Clamp(_phaseElapsedSec / FadeOutDurationSec, 0.0, 1.0)
            : 1f - (float)Math.Clamp(_phaseElapsedSec / FadeInDurationSec, 0.0, 1.0);

        float eased = t * t * (3f - 2f * t);
        if (eased <= 0.002f)
            return;

        Color fadeColor = UiTheme.WithAlpha(_themes.Current.BackgroundBase, eased);
        Raylib.DrawRectangle(0, 0, Math.Max(1, Raylib.GetScreenWidth()), Math.Max(1, Raylib.GetScreenHeight()), fadeColor);
    }

    public void Shutdown()
    {
        CloseOverlay();
        CurrentScreen?.OnExit();
        CurrentScreen = null;
        _pendingScreen = null;
        _phase = TransitionPhase.Idle;
        _phaseElapsedSec = 0.0;
    }

    private enum TransitionPhase
    {
        Idle,
        FadeOut,
        FadeIn
    }
}
