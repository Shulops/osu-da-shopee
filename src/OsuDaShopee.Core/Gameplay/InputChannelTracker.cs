using System.Numerics;

namespace OsuDaShopee.Core.Gameplay;

public enum InputChannelId
{
    Key1 = 0,
    Key2 = 1,
    MouseLeft = 2,
    MouseRight = 3
}

public readonly record struct InputChannelSnapshot(
    InputChannelId Id,
    bool IsDown,
    bool JustPressed,
    int TotalPresses);

/// <summary>
/// Tracks 4 independent gameplay input channels (K1, K2, M1, M2) with edge detection,
/// cumulative press counters for the key overlay, and optional gameplay mouse-button lockout.
/// </summary>
public sealed class InputChannelTracker
{
    private const int ChannelCount = 4;

    private readonly bool[] _isDown = new bool[ChannelCount];
    private readonly bool[] _justPressed = new bool[ChannelCount];
    private readonly int[] _totalPresses = new int[ChannelCount];

    public void Reset()
    {
        Array.Clear(_isDown);
        Array.Clear(_justPressed);
        Array.Clear(_totalPresses);
    }

    public void ResetHeldStates()
    {
        Array.Clear(_isDown);
        Array.Clear(_justPressed);
    }

    public void ResetPressCounts()
    {
        Array.Clear(_totalPresses);
    }

    public GameplayInputState Update(
        Vector2 cursorPlayfieldPos,
        bool key1Down,
        bool key2Down,
        bool mouseLeftDown,
        bool mouseRightDown,
        bool disableMouseButtonsInGameplay)
    {
        bool effectiveM1 = !disableMouseButtonsInGameplay && mouseLeftDown;
        bool effectiveM2 = !disableMouseButtonsInGameplay && mouseRightDown;

        int pressEvents = 0;
        bool anyHold = false;

        pressEvents += StepChannel(0, key1Down, ref anyHold);
        pressEvents += StepChannel(1, key2Down, ref anyHold);
        pressEvents += StepChannel(2, effectiveM1, ref anyHold);
        pressEvents += StepChannel(3, effectiveM2, ref anyHold);

        return new GameplayInputState(cursorPlayfieldPos, pressEvents, anyHold);
    }

    public InputChannelSnapshot GetChannel(InputChannelId id)
    {
        int idx = (int)id;
        if ((uint)idx >= ChannelCount)
            throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown input channel.");

        return new InputChannelSnapshot(id, _isDown[idx], _justPressed[idx], _totalPresses[idx]);
    }

    private int StepChannel(int index, bool rawDown, ref bool anyHold)
    {
        bool pressedThisFrame = rawDown && !_isDown[index];
        _isDown[index] = rawDown;
        _justPressed[index] = pressedThisFrame;

        if (rawDown)
            anyHold = true;

        if (!pressedThisFrame)
            return 0;

        _totalPresses[index]++;
        return 1;
    }
}
