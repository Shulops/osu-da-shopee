using System.Numerics;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;
using OsuDaShopee.Core.Settings;
using Raylib_cs;

namespace OsuDaShopee.Game.Platform;

/// <summary>
/// Platform input adapter wrapping <see cref="InputChannelTracker"/>, Raw Input mouse delta vs.
/// absolute tablet cursor mode, and human-readable keybind names.
/// </summary>
public sealed class InputManager
{
    private const float InitialRawSnapThresholdSq = 140f * 140f;

    private readonly InputChannelTracker _tracker = new();
    private readonly bool[] _suppressedUntilRelease = new bool[4];
    private bool _activeRawInput;
    private bool _justEnteredRawMode;

    public Vector2 VirtualCursorScreenPos { get; private set; }
    public bool IsInGameplayMode { get; private set; }
    internal InputChannelTracker Tracker => _tracker;

    public void EnterGameplay(UserSettings settings, Vector2 currentScreenPos, bool resetPressCounts = true)
    {
        ArgumentNullException.ThrowIfNull(settings);

        PrepareTrackerForGameplay(resetPressCounts);
        SetSuppressedUntilRelease(
            IsKeyDownSafe(settings.Key1),
            IsKeyDownSafe(settings.Key2),
            Raylib.IsMouseButtonDown(MouseButton.Left),
            Raylib.IsMouseButtonDown(MouseButton.Right));
        VirtualCursorScreenPos = SanitizeScreenPos(currentScreenPos);
        IsInGameplayMode = true;
        _activeRawInput = settings.RawInputEnabled;

        if (_activeRawInput)
        {
            Raylib.DisableCursor();
            _ = Raylib.GetMouseDelta();
            _justEnteredRawMode = true;
        }
        else
        {
            Raylib.HideCursor();
            _justEnteredRawMode = false;
        }
    }

    internal void PrepareTrackerForGameplay(bool resetPressCounts)
    {
        Array.Clear(_suppressedUntilRelease);
        if (resetPressCounts)
            _tracker.Reset();
        else
            _tracker.ResetHeldStates();
    }

    internal void SetSuppressedUntilRelease(
        bool key1Held,
        bool key2Held,
        bool mouseLeftHeld,
        bool mouseRightHeld)
    {
        _suppressedUntilRelease[(int)InputChannelId.Key1] = key1Held;
        _suppressedUntilRelease[(int)InputChannelId.Key2] = key2Held;
        _suppressedUntilRelease[(int)InputChannelId.MouseLeft] = mouseLeftHeld;
        _suppressedUntilRelease[(int)InputChannelId.MouseRight] = mouseRightHeld;
    }

    public void ExitGameplay()
    {
        if (!IsInGameplayMode)
            return;

        Array.Clear(_suppressedUntilRelease);

        if (_activeRawInput)
            Raylib.EnableCursor();
        else
            Raylib.ShowCursor();

        int mx = (int)MathF.Round(VirtualCursorScreenPos.X);
        int my = (int)MathF.Round(VirtualCursorScreenPos.Y);
        Raylib.SetMousePosition(mx, my);

        IsInGameplayMode = false;
        _justEnteredRawMode = false;
    }

    public void SyncRawInputMode(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsInGameplayMode)
        {
            _activeRawInput = settings.RawInputEnabled;
            return;
        }

        if (settings.RawInputEnabled == _activeRawInput)
            return;

        if (settings.RawInputEnabled)
        {
            Raylib.ShowCursor();
            Raylib.DisableCursor();
            _ = Raylib.GetMouseDelta();
            _justEnteredRawMode = true;
            _activeRawInput = true;
        }
        else
        {
            Raylib.EnableCursor();
            Raylib.SetMousePosition(
                (int)MathF.Round(VirtualCursorScreenPos.X),
                (int)MathF.Round(VirtualCursorScreenPos.Y));
            Raylib.HideCursor();
            _justEnteredRawMode = false;
            _activeRawInput = false;
        }
    }

    public GameplayInputState SampleGameplayInput(
        UserSettings settings,
        PlayfieldTransform tf,
        float screenW,
        float screenH)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(tf);

        if (IsInGameplayMode && settings.RawInputEnabled != _activeRawInput)
            SyncRawInputMode(settings);

        if (settings.RawInputEnabled)
        {
            Vector2 delta = Raylib.GetMouseDelta();
            if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y))
                delta = Vector2.Zero;

            if (_justEnteredRawMode)
            {
                _justEnteredRawMode = false;
                if (delta.LengthSquared() > InitialRawSnapThresholdSq)
                    delta = Vector2.Zero;
            }

            VirtualCursorScreenPos = StepVirtualCursor(
                VirtualCursorScreenPos,
                delta,
                settings.MouseSensitivity,
                screenW,
                screenH);
        }
        else
        {
            float maxW = float.IsFinite(screenW) && screenW > 1f ? screenW : 1f;
            float maxH = float.IsFinite(screenH) && screenH > 1f ? screenH : 1f;
            Vector2 nextPos = Raylib.GetMousePosition();
            VirtualCursorScreenPos = new Vector2(
                Math.Clamp(float.IsFinite(nextPos.X) ? nextPos.X : VirtualCursorScreenPos.X, 0f, maxW),
                Math.Clamp(float.IsFinite(nextPos.Y) ? nextPos.Y : VirtualCursorScreenPos.Y, 0f, maxH));
        }

        bool key1Down = IsKeyDownSafe(settings.Key1);
        bool key2Down = IsKeyDownSafe(settings.Key2);
        bool mouseLeftDown = Raylib.IsMouseButtonDown(MouseButton.Left);
        bool mouseRightDown = Raylib.IsMouseButtonDown(MouseButton.Right);

        Vector2 playfieldPos = tf.ScreenToPlayfield(VirtualCursorScreenPos);
        return SampleFromRawState(
            playfieldPos,
            key1Down,
            key2Down,
            mouseLeftDown,
            mouseRightDown,
            settings.DisableMouseButtonsInGameplay);
    }

    internal GameplayInputState SampleFromRawState(
        Vector2 cursorPlayfieldPos,
        bool rawKey1Down,
        bool rawKey2Down,
        bool rawMouseLeftDown,
        bool rawMouseRightDown,
        bool disableMouseButtonsInGameplay)
    {
        bool effKey1 = ApplySuppressMask(InputChannelId.Key1, rawKey1Down);
        bool effKey2 = ApplySuppressMask(InputChannelId.Key2, rawKey2Down);
        bool effMouseLeft = ApplySuppressMask(InputChannelId.MouseLeft, rawMouseLeftDown);
        bool effMouseRight = ApplySuppressMask(InputChannelId.MouseRight, rawMouseRightDown);

        return _tracker.Update(
            cursorPlayfieldPos,
            effKey1,
            effKey2,
            effMouseLeft,
            effMouseRight,
            disableMouseButtonsInGameplay);
    }

    private bool ApplySuppressMask(InputChannelId id, bool rawDown)
    {
        int idx = (int)id;
        if (!_suppressedUntilRelease[idx])
            return rawDown;

        if (!rawDown)
            _suppressedUntilRelease[idx] = false;

        return false;
    }

    public InputChannelSnapshot GetChannel(InputChannelId id) => _tracker.GetChannel(id);

    public void Reset()
    {
        _tracker.Reset();
        Array.Clear(_suppressedUntilRelease);
    }

    public static string GetKeyDisplayName(int raylibKeyCode)
    {
        if (raylibKeyCode >= (int)KeyboardKey.A && raylibKeyCode <= (int)KeyboardKey.Z)
            return ((KeyboardKey)raylibKeyCode).ToString();

        return (KeyboardKey)raylibKeyCode switch
        {
            KeyboardKey.Null => "NONE",
            KeyboardKey.Space => "SPACE",
            KeyboardKey.Escape => "ESC",
            KeyboardKey.Enter => "ENTER",
            KeyboardKey.Tab => "TAB",
            KeyboardKey.Backspace => "BACK",
            KeyboardKey.Grave => "`",
            KeyboardKey.Minus => "-",
            KeyboardKey.Equal => "=",
            KeyboardKey.LeftBracket => "[",
            KeyboardKey.RightBracket => "]",
            KeyboardKey.Backslash => "\\",
            KeyboardKey.Semicolon => ";",
            KeyboardKey.Apostrophe => "'",
            KeyboardKey.Comma => ",",
            KeyboardKey.Period => ".",
            KeyboardKey.Slash => "/",
            KeyboardKey.Zero => "0",
            KeyboardKey.One => "1",
            KeyboardKey.Two => "2",
            KeyboardKey.Three => "3",
            KeyboardKey.Four => "4",
            KeyboardKey.Five => "5",
            KeyboardKey.Six => "6",
            KeyboardKey.Seven => "7",
            KeyboardKey.Eight => "8",
            KeyboardKey.Nine => "9",
            KeyboardKey.LeftShift => "LSHIFT",
            KeyboardKey.RightShift => "RSHIFT",
            KeyboardKey.LeftControl => "LCTRL",
            KeyboardKey.RightControl => "RCTRL",
            KeyboardKey.LeftAlt => "LALT",
            KeyboardKey.RightAlt => "RALT",
            KeyboardKey.Up => "UP",
            KeyboardKey.Down => "DOWN",
            KeyboardKey.Left => "LEFT",
            KeyboardKey.Right => "RIGHT",
            KeyboardKey.Insert => "INS",
            KeyboardKey.Delete => "DEL",
            KeyboardKey.Home => "HOME",
            KeyboardKey.End => "END",
            KeyboardKey.PageUp => "PGUP",
            KeyboardKey.PageDown => "PGDN",
            KeyboardKey.CapsLock => "CAPS",
            KeyboardKey.F1 => "F1",
            KeyboardKey.F2 => "F2",
            KeyboardKey.F3 => "F3",
            KeyboardKey.F4 => "F4",
            KeyboardKey.F5 => "F5",
            KeyboardKey.F6 => "F6",
            KeyboardKey.F7 => "F7",
            KeyboardKey.F8 => "F8",
            KeyboardKey.F9 => "F9",
            KeyboardKey.F10 => "F10",
            KeyboardKey.F11 => "F11",
            KeyboardKey.F12 => "F12",
            KeyboardKey.Kp0 => "KP0",
            KeyboardKey.Kp1 => "KP1",
            KeyboardKey.Kp2 => "KP2",
            KeyboardKey.Kp3 => "KP3",
            KeyboardKey.Kp4 => "KP4",
            KeyboardKey.Kp5 => "KP5",
            KeyboardKey.Kp6 => "KP6",
            KeyboardKey.Kp7 => "KP7",
            KeyboardKey.Kp8 => "KP8",
            KeyboardKey.Kp9 => "KP9",
            KeyboardKey.KpDecimal => "KP.",
            KeyboardKey.KpDivide => "KP/",
            KeyboardKey.KpMultiply => "KP*",
            KeyboardKey.KpSubtract => "KP-",
            KeyboardKey.KpAdd => "KP+",
            KeyboardKey.KpEnter => "KPENT",
            _ => $"KEY {raylibKeyCode}"
        };
    }

    private static bool IsKeyDownSafe(int raylibKeyCode) =>
        raylibKeyCode > 0 && Raylib.IsKeyDown((KeyboardKey)raylibKeyCode);

    internal static float SanitizeSensitivity(float sensitivity) =>
        float.IsFinite(sensitivity) ? Math.Clamp(sensitivity, 0.4f, 3.0f) : 1.0f;

    internal static Vector2 StepVirtualCursor(
        Vector2 currentScreenPos,
        Vector2 rawDelta,
        float sensitivity,
        float screenW,
        float screenH)
    {
        float maxW = float.IsFinite(screenW) && screenW > 1f ? screenW : 1f;
        float maxH = float.IsFinite(screenH) && screenH > 1f ? screenH : 1f;

        Vector2 safePos = new(
            float.IsFinite(currentScreenPos.X) ? Math.Clamp(currentScreenPos.X, 0f, maxW) : 0f,
            float.IsFinite(currentScreenPos.Y) ? Math.Clamp(currentScreenPos.Y, 0f, maxH) : 0f);

        Vector2 safeDelta = float.IsFinite(rawDelta.X) && float.IsFinite(rawDelta.Y)
            ? rawDelta
            : Vector2.Zero;

        float safeSensitivity = SanitizeSensitivity(sensitivity);
        Vector2 next = safePos + safeDelta * safeSensitivity;

        return new Vector2(
            Math.Clamp(float.IsFinite(next.X) ? next.X : safePos.X, 0f, maxW),
            Math.Clamp(float.IsFinite(next.Y) ? next.Y : safePos.Y, 0f, maxH));
    }

    private static Vector2 SanitizeScreenPos(Vector2 p) =>
        new(float.IsFinite(p.X) ? p.X : 0f, float.IsFinite(p.Y) ? p.Y : 0f);
}
