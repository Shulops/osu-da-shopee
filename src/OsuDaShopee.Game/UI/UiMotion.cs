using System.Numerics;

namespace OsuDaShopee.Game.UI;

/// <summary>
/// Easing curves and frame-rate-independent damping utilities modeled after osu!framework's
/// <c>DefaultEasingFunction</c> (OutQuint, OutCubic, OutBack) and <c>Interpolation.DampContinuously</c>.
/// </summary>
public static class UiMotion
{
    private const float BackOvershoot = 1.70158f;

    /// <summary>
    /// Quintic ease-out curve: rapid initial impulse that glides smoothly to rest (<c>1 + (t - 1)^5</c>).
    /// </summary>
    public static float OutQuint(float t)
    {
        if (!float.IsFinite(t))
            return 0f;

        float u = Math.Clamp(t, 0f, 1f) - 1f;
        return u * u * u * u * u + 1f;
    }

    public static float InQuint(float t)
    {
        if (!float.IsFinite(t))
            return 0f;

        float u = Math.Clamp(t, 0f, 1f);
        return u * u * u * u * u;
    }

    public static float OutCubic(float t)
    {
        if (!float.IsFinite(t))
            return 0f;

        float u = Math.Clamp(t, 0f, 1f) - 1f;
        return u * u * u + 1f;
    }

    public static float OutBack(float t)
    {
        if (!float.IsFinite(t))
            return 0f;

        float u = Math.Clamp(t, 0f, 1f) - 1f;
        return u * u * ((BackOvershoot + 1f) * u + BackOvershoot) + 1f;
    }

    /// <summary>
    /// Frame-rate-independent exponential damping towards <paramref name="target"/>
    /// where <paramref name="halfTimeSec"/> is the duration required to close half the remaining distance.
    /// </summary>
    public static float Damp(float current, float target, float halfTimeSec, float dtSec)
    {
        if (!float.IsFinite(current))
            return float.IsFinite(target) ? target : 0f;
        if (!float.IsFinite(target))
            return current;
        if (!float.IsFinite(dtSec) || dtSec <= 0f)
            return current;
        if (!float.IsFinite(halfTimeSec) || halfTimeSec <= 1e-5f)
            return target;

        float factor = 1f - MathF.Pow(0.5f, dtSec / halfTimeSec);
        return current + (target - current) * factor;
    }

    public static Vector2 Damp(Vector2 current, Vector2 target, float halfTimeSec, float dtSec) =>
        new(
            Damp(current.X, target.X, halfTimeSec, dtSec),
            Damp(current.Y, target.Y, halfTimeSec, dtSec));
}
