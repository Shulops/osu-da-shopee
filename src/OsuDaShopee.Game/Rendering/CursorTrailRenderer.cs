using System.Numerics;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Frame-rate-independent 24-point cursor trail ring buffer and custom themed cursor renderer.
/// Uses preallocated storage with zero per-frame heap allocations.
/// </summary>
public sealed class CursorTrailRenderer
{
    public const int Capacity = 24;
    public const double LifetimeSec = 0.11;
    private const double MinSampleIntervalSec = 0.0045;
    private const float MinSampleMoveSq = 1.0f;

    private readonly TrailPoint[] _ring = new TrailPoint[Capacity];
    private int _head;
    private int _count;

    public int ActivePointCount => _count;

    public void Reset()
    {
        _head = 0;
        _count = 0;
    }

    public void Push(Vector2 screenPos, double nowSec)
    {
        if (!float.IsFinite(screenPos.X) || !float.IsFinite(screenPos.Y) || !double.IsFinite(nowSec))
            return;

        if (_count > 0)
        {
            int lastIdx = (_head - 1 + Capacity) % Capacity;
            TrailPoint last = _ring[lastIdx];
            if (nowSec < last.TimestampSec)
            {
                Reset();
            }
            else if (nowSec - last.TimestampSec < MinSampleIntervalSec &&
                     Vector2.DistanceSquared(last.Position, screenPos) < MinSampleMoveSq)
            {
                return;
            }
        }

        _ring[_head] = new TrailPoint(screenPos, nowSec);
        _head = (_head + 1) % Capacity;
        if (_count < Capacity)
            _count++;
    }

    public void Draw(
        Vector2 currentScreenPos,
        double nowSec,
        float cursorSize,
        bool trailEnabled,
        UiTheme theme,
        OsuSkinManager? skin = null,
        bool isPressed = false)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (!float.IsFinite(currentScreenPos.X) || !float.IsFinite(currentScreenPos.Y))
            return;

        float scale = Math.Clamp(cursorSize, 0.5f, 2.0f);

        if (skin?.Cursor is SkinSprite cursorSprite && cursorSprite.IsLoaded)
        {
            DrawSkinnedCursor(currentScreenPos, nowSec, scale, trailEnabled, skin, cursorSprite, isPressed);
            return;
        }

        float baseRadius = 11.5f * scale;

        if (trailEnabled && _count > 0 && double.IsFinite(nowSec))
        {
            bool useAdditive = !theme.IsLightMode;
            if (useAdditive)
                Raylib.BeginBlendMode(BlendMode.Additive);

            int start = (_head - _count + Capacity) % Capacity;
            bool hasPrev = false;
            Vector2 prevPos = Vector2.Zero;
            Color prevColor = default;
            float prevRadius = 0f;

            for (int i = 0; i < _count; i++)
            {
                TrailPoint pt = _ring[(start + i) % Capacity];
                double age = nowSec - pt.TimestampSec;
                if (age < 0.0 || age >= LifetimeSec)
                    continue;

                float life = 1f - (float)(age / LifetimeSec);
                float eased = life * life;
                Color col = UiTheme.LerpColor(theme.CursorTrailEnd, theme.CursorTrailStart, life);
                col = UiTheme.WithAlpha(col, eased * 0.85f);
                float radius = baseRadius * (0.28f + 0.62f * life);

                if (hasPrev)
                {
                    float segmentWidth = (prevRadius + radius);
                    Color segColor = UiTheme.LerpColor(prevColor, col, 0.5f);
                    Raylib.DrawLineEx(prevPos, pt.Position, segmentWidth, segColor);
                }

                Raylib.DrawCircleV(pt.Position, radius, col);
                prevPos = pt.Position;
                prevColor = col;
                prevRadius = radius;
                hasPrev = true;
            }

            if (hasPrev && Vector2.DistanceSquared(prevPos, currentScreenPos) > 0.25f)
            {
                Color tipColor = UiTheme.WithAlpha(theme.CursorTrailStart, 0.85f);
                Raylib.DrawLineEx(prevPos, currentScreenPos, prevRadius + baseRadius * 0.85f, tipColor);
            }

            if (useAdditive)
                Raylib.EndBlendMode();
        }

        // Custom crisp cursor
        if (!theme.IsLightMode)
        {
            Raylib.DrawCircleV(currentScreenPos, baseRadius * 1.38f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.22f));
        }

        Raylib.DrawCircleV(currentScreenPos, baseRadius * 0.96f, UiTheme.WithAlpha(theme.PrimaryAccent, 0.92f));
        Raylib.DrawCircleV(currentScreenPos, baseRadius * 0.72f, theme.CursorCore);
        Raylib.DrawCircleV(currentScreenPos, baseRadius * 0.28f, theme.SecondaryAccent);
    }

    private void DrawSkinnedCursor(
        Vector2 currentScreenPos,
        double nowSec,
        float scale,
        bool trailEnabled,
        OsuSkinManager skin,
        SkinSprite cursorSprite,
        bool isPressed)
    {
        float expand = (isPressed && skin.ActiveIni.CursorExpand) ? 1.18f : 1.0f;
        float baseScale = scale * 0.68f; // Normalized to standard 1080p osu! cursor sizing

        if (trailEnabled && _count > 0 && double.IsFinite(nowSec) && skin.CursorTrail is SkinSprite trailSprite && trailSprite.IsLoaded && !trailSprite.IsBlank)
        {
            int start = (_head - _count + Capacity) % Capacity;
            float trailW = trailSprite.LogicalWidth * baseScale;
            float trailH = trailSprite.LogicalHeight * baseScale;

            for (int i = 0; i < _count; i++)
            {
                TrailPoint pt = _ring[(start + i) % Capacity];
                double age = nowSec - pt.TimestampSec;
                if (age < 0.0 || age >= LifetimeSec)
                    continue;

                float life = 1f - (float)(age / LifetimeSec);
                float alpha = life * life * 0.85f;
                skin.DrawSpriteCentered(trailSprite, pt.Position, trailW, trailH, 0f, UiTheme.WithAlpha(Color.White, alpha));
            }
        }

        float rotDeg = skin.ActiveIni.CursorRotate && double.IsFinite(nowSec)
            ? (float)((nowSec * 36.0) % 360.0)
            : 0f;

        float cw = cursorSprite.LogicalWidth * baseScale * expand;
        float ch = cursorSprite.LogicalHeight * baseScale * expand;
        if (skin.ActiveIni.CursorCentre)
        {
            skin.DrawSpriteCentered(cursorSprite, currentScreenPos, cw, ch, rotDeg, Color.White);
        }
        else
        {
            Rectangle src = new(0f, 0f, cursorSprite.Texture.Width, cursorSprite.Texture.Height);
            Rectangle dst = new(currentScreenPos.X, currentScreenPos.Y, cw, ch);
            Raylib.DrawTexturePro(cursorSprite.Texture, src, dst, Vector2.Zero, 0f, Color.White);
        }

        if (skin.CursorMiddle is SkinSprite midSprite && midSprite.IsLoaded && !midSprite.IsBlank)
        {
            skin.DrawSpriteCentered(
                midSprite,
                currentScreenPos,
                midSprite.LogicalWidth * baseScale,
                midSprite.LogicalHeight * baseScale,
                0f,
                Color.White);
        }
    }

    private readonly record struct TrailPoint(Vector2 Position, double TimestampSec);
}
