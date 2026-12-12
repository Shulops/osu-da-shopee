using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Deterministic osu!standard Autoplay bot that smoothly glides the cursor between hit objects,
/// hits circles/slider heads at exact StartTimeMs (0ms error / 300), tracks slider balls across
/// all repeats/ticks, and spins spinners at ~420 RPM while alternating K1/K2 key presses.
/// </summary>
public sealed class AutoplayController
{
    private static readonly Vector2 PlayfieldCenter = new(256f, 192f);
    private const float SpinnerOrbitRadiusOsu = 66f;
    private const double SpinnerRotationsPerSec = 7.0; // 420 RPM (comfortably clears OD 10 + bonus spins)
    private const double MaxGlideWindowMs = 650.0;

    private readonly HitObject[] _objects;
    private readonly SliderCurve?[] _curves;
    private readonly bool[] _pressedHead;
    private bool _nextKeyIsKey2;

    public AutoplayController(Beatmap beatmap)
    {
        ArgumentNullException.ThrowIfNull(beatmap);

        _objects = HpSystem.SortObjectsByStartTime(beatmap.Objects);
        _curves = new SliderCurve?[_objects.Length];
        _pressedHead = new bool[_objects.Length];

        for (int i = 0; i < _objects.Length; i++)
        {
            if (_objects[i] is Slider slider)
            {
                IReadOnlyList<Vector2> pts = slider.ControlPoints.Count > 0
                    ? slider.ControlPoints
                    : [slider.Position];
                _curves[i] = SliderCurve.Build(slider.CurveType, pts, slider.PixelLength);
            }
        }
    }

    public bool LastKey1Down { get; private set; }
    public bool LastKey2Down { get; private set; }

    public void Reset()
    {
        Array.Clear(_pressedHead);
        _nextKeyIsKey2 = false;
        LastKey1Down = false;
        LastKey2Down = false;
    }

    /// <summary>
    /// Computes the synthetic <see cref="GameplayInputState"/> for <paramref name="currentTimeMs"/>.
    /// </summary>
    public GameplayInputState Sample(double currentTimeMs, IReadOnlyList<ObjectRuntimeState> states)
    {
        if (!double.IsFinite(currentTimeMs) || _objects.Length == 0)
        {
            LastKey1Down = false;
            LastKey2Down = false;
            return new GameplayInputState(PlayfieldCenter, 0, false);
        }

        // 1. Check if any object is currently active (slider/spinner in progress) or ready to be hit now
        int pressEvents = 0;
        bool holdActive = false;
        bool cursorSet = false;
        Vector2 cursorPos = PlayfieldCenter;

        for (int i = 0; i < _objects.Length; i++)
        {
            ObjectRuntimeState st = states[i];
            if (st.IsCompleted)
                continue;

            HitObject obj = _objects[i];

            if (obj is Spinner spinner)
            {
                if (currentTimeMs >= spinner.StartTimeMs && currentTimeMs <= spinner.EndTimeMs)
                {
                    double elapsedSec = (currentTimeMs - spinner.StartTimeMs) / 1000.0;
                    double angle = elapsedSec * SpinnerRotationsPerSec * System.Math.PI * 2.0;
                    cursorPos = PlayfieldCenter + new Vector2(
                        (float)(SpinnerOrbitRadiusOsu * System.Math.Cos(angle)),
                        (float)(SpinnerOrbitRadiusOsu * System.Math.Sin(angle)));
                    holdActive = true;
                    cursorSet = true;
                    break;
                }
            }
            else if (obj is Slider slider)
            {
                double endMs = System.Math.Max(slider.StartTimeMs, slider.EndTimeMs);
                if (currentTimeMs >= slider.StartTimeMs && currentTimeMs <= endMs)
                {
                    if (!_pressedHead[i] && !st.IsHeadHit)
                    {
                        _pressedHead[i] = true;
                        pressEvents++;
                        _nextKeyIsKey2 = !_nextKeyIsKey2;
                    }

                    double totalDur = System.Math.Max(1.0, endMs - slider.StartTimeMs);
                    double spanT = System.Math.Clamp((currentTimeMs - slider.StartTimeMs) / totalDur, 0.0, 1.0);
                    int repeats = System.Math.Max(1, slider.Repeats);
                    cursorPos = _curves[i] is { } curve
                        ? curve.PositionAtSpanProgress(spanT, repeats)
                        : slider.Position;
                    holdActive = true;
                    cursorSet = true;
                    break;
                }
            }
            else if (obj is HitCircle circle)
            {
                if (!_pressedHead[i] && currentTimeMs >= circle.StartTimeMs)
                {
                    _pressedHead[i] = true;
                    cursorPos = circle.Position;
                    pressEvents++;
                    holdActive = true;
                    cursorSet = true;
                    _nextKeyIsKey2 = !_nextKeyIsKey2;
                    break;
                }
            }
        }

        // 2. If not actively hitting/tracking, smoothly glide from the previous object's end to the next object's start
        if (!cursorSet)
        {
            int nextIdx = -1;
            for (int i = 0; i < _objects.Length; i++)
            {
                if (!states[i].IsCompleted && _objects[i].StartTimeMs >= currentTimeMs)
                {
                    nextIdx = i;
                    break;
                }
            }

            if (nextIdx >= 0)
            {
                Vector2 nextPos = GetObjectStartPos(nextIdx);
                double nextStartMs = _objects[nextIdx].StartTimeMs;

                Vector2 prevPos = nextIdx > 0 ? GetObjectEndPos(nextIdx - 1) : PlayfieldCenter;
                double prevEndMs = nextIdx > 0
                    ? System.Math.Max(_objects[nextIdx - 1].StartTimeMs, _objects[nextIdx - 1].EndTimeMs)
                    : nextStartMs - MaxGlideWindowMs;

                double travelStartMs = System.Math.Max(prevEndMs, nextStartMs - MaxGlideWindowMs);
                double spanMs = System.Math.Max(1.0, nextStartMs - travelStartMs);
                float t = (float)System.Math.Clamp((currentTimeMs - travelStartMs) / spanMs, 0.0, 1.0);
                // Smooth cubic ease-in-out glide between notes
                float eased = t * t * (3f - 2f * t);
                cursorPos = Vector2.Lerp(prevPos, nextPos, eased);
            }
            else
            {
                cursorPos = GetObjectEndPos(_objects.Length - 1);
            }
        }

        if (holdActive || pressEvents > 0)
        {
            LastKey1Down = !_nextKeyIsKey2;
            LastKey2Down = _nextKeyIsKey2;
        }
        else
        {
            LastKey1Down = false;
            LastKey2Down = false;
        }

        return new GameplayInputState(cursorPos, pressEvents, holdActive);
    }

    private Vector2 GetObjectStartPos(int idx) => _objects[idx] switch
    {
        Slider s when _curves[idx] is { } c => c.PositionAtProgress(0.0),
        Spinner => PlayfieldCenter,
        var o => o.Position
    };

    private Vector2 GetObjectEndPos(int idx) => _objects[idx] switch
    {
        Slider s when _curves[idx] is { } c => c.PositionAtSpanProgress(1.0, System.Math.Max(1, s.Repeats)),
        Spinner => PlayfieldCenter,
        var o => o.Position
    };
}
