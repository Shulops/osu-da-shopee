using System.Numerics;

namespace OsuDaShopee.Core.Math;

/// <summary>
/// Maps canonical 512x384 osu! playfield coordinates to and from screen pixel coordinates,
/// centered cleanly within ~85% of the viewport height (and width on narrow displays).
/// </summary>
public sealed class PlayfieldTransform
{
    public const float PlayfieldWidth = 512f;
    public const float PlayfieldHeight = 384f;
    private const float ViewportFillRatio = 0.85f;

    private PlayfieldTransform(float scale, Vector2 offset)
    {
        Scale = scale;
        Offset = offset;
    }

    public float Scale { get; }
    public Vector2 Offset { get; }

    public static PlayfieldTransform Create(float screenWidth, float screenHeight)
    {
        float safeWidth = float.IsFinite(screenWidth) && screenWidth > 1f ? screenWidth : 1f;
        float safeHeight = float.IsFinite(screenHeight) && screenHeight > 1f ? screenHeight : 1f;

        float scale = MathF.Min(
            (safeWidth * ViewportFillRatio) / PlayfieldWidth,
            (safeHeight * ViewportFillRatio) / PlayfieldHeight);

        if (scale < 1e-4f || !float.IsFinite(scale))
            scale = 1e-4f;

        Vector2 offset = new(
            (safeWidth - PlayfieldWidth * scale) * 0.5f,
            (safeHeight - PlayfieldHeight * scale) * 0.5f);

        return new PlayfieldTransform(scale, offset);
    }

    public Vector2 PlayfieldToScreen(Vector2 playfieldPos) => Offset + playfieldPos * Scale;

    public Vector2 ScreenToPlayfield(Vector2 screenPos) => (screenPos - Offset) / Scale;

    public float ScaleLength(float osuPx) => osuPx * Scale;
}
