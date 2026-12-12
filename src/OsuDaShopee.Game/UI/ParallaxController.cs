using System.Numerics;

namespace OsuDaShopee.Game.UI;

/// <summary>
/// Cursor-driven multi-layer parallax state inspired by osu!lazer's ParallaxContainer.
/// Normalizes cursor position relative to screen center ([-0.5, 0.5]), applies frame-rate-independent
/// delta-time damping, and exposes scaled offsets + overscan ratios so backdrops never expose empty edges.
/// </summary>
public sealed class ParallaxController
{
    public const float DefaultHalfTimeSec = 0.085f;
    public const float DefaultBackgroundShiftPx = 30f;
    public const float DefaultMenuShiftPx = 10f;

    private Vector2 _smoothedNormalized;

    /// <summary>
    /// Current smoothed normalized cursor displacement in [-0.5, 0.5] per axis.
    /// </summary>
    public Vector2 NormalizedOffset => _smoothedNormalized;

    public void Reset()
    {
        _smoothedNormalized = Vector2.Zero;
    }

    /// <summary>
    /// Advances parallax state toward the current cursor position relative to screen center.
    /// </summary>
    public void Update(Vector2 mousePos, float screenW, float screenH, double dtSec, float halfTimeSec = DefaultHalfTimeSec)
    {
        float safeW = MathF.Max(1f, screenW);
        float safeH = MathF.Max(1f, screenH);

        Vector2 target = Vector2.Zero;
        if (float.IsFinite(mousePos.X) && float.IsFinite(mousePos.Y))
        {
            float nx = Math.Clamp(mousePos.X / safeW - 0.5f, -0.5f, 0.5f);
            float ny = Math.Clamp(mousePos.Y / safeH - 0.5f, -0.5f, 0.5f);
            target = new Vector2(nx, ny);
        }

        float safeDt = double.IsFinite(dtSec) && dtSec > 0.0 ? (float)Math.Min(dtSec, 0.05) : 0f;
        _smoothedNormalized = UiMotion.Damp(_smoothedNormalized, target, halfTimeSec, safeDt);
    }

    /// <summary>
    /// Returns the pixel offset for a layer. Negative sign moves the background subtly opposite to the cursor
    /// (depth behind glass); pass <paramref name="invert"/> = false for foreground elements that lean toward the cursor.
    /// </summary>
    public Vector2 GetLayerOffset(float maxShiftPx, float intensityMultiplier, bool invert = true)
    {
        float clampedIntensity = float.IsFinite(intensityMultiplier) ? Math.Clamp(intensityMultiplier, 0f, 2f) : 1f;
        if (clampedIntensity <= 0.0001f || !float.IsFinite(maxShiftPx) || maxShiftPx <= 0f)
            return Vector2.Zero;

        float sign = invert ? -1f : 1f;
        // _smoothedNormalized is in [-0.5, 0.5], so multiplying by 2 maps edge-to-edge to [-maxShiftPx, +maxShiftPx].
        return _smoothedNormalized * (2f * maxShiftPx * clampedIntensity * sign);
    }

    /// <summary>
    /// Computes the minimum uniform zoom scale (&gt;= 1.0) required so a full-screen backdrop shifted by
    /// up to <paramref name="maxShiftPx"/> * <paramref name="intensityMultiplier"/> never exposes screen edges.
    /// </summary>
    public static float ComputeOverscanScale(float maxShiftPx, float intensityMultiplier, float screenW, float screenH)
    {
        float clampedIntensity = float.IsFinite(intensityMultiplier) ? Math.Clamp(intensityMultiplier, 0f, 2f) : 1f;
        if (clampedIntensity <= 0.0001f || !float.IsFinite(maxShiftPx) || maxShiftPx <= 0f)
            return 1f;

        float safeW = MathF.Max(1f, screenW);
        float safeH = MathF.Max(1f, screenH);
        float maxDisp = maxShiftPx * clampedIntensity + 2f; // +2px safety bleed for subpixel bilinear filtering
        float scaleX = 1f + (maxDisp * 2f) / safeW;
        float scaleY = 1f + (maxDisp * 2f) / safeH;
        return MathF.Max(scaleX, scaleY);
    }
}
