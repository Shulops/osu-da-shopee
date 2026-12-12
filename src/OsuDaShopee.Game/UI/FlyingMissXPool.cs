using System.Numerics;
using Raylib_cs;

namespace OsuDaShopee.Game.UI;

/// <summary>
/// Pre-allocated, zero-allocation particle pool for vibrant flying red "X" miss indicators
/// inspired by osu!lazer's <c>OsuJudgementPiece</c> / <c>DrawableJudgement</c>.
/// Each "X" spawns with an upward/diagonal impulse, angular rotation, gravity arc,
/// 1.25x -> 1.0x OutQuint scale pop, and smooth 550ms-720ms fade-out.
/// </summary>
public sealed class FlyingMissXPool
{
    public const int Capacity = 32;
    public const float MinDurationSec = 0.54f;
    public const float MaxDurationSec = 0.72f;
    public const float InitialPopScale = 1.25f;
    public const float SettledScale = 1.00f;
    public const float BaseGravityPxPerSec2 = 720f;

    public static readonly Color CoreRed = new(0xED, 0x11, 0x21, 255);     // #ED1121
    public static readonly Color VibrantRed = new(0xFF, 0x33, 0x44, 255);  // #FF3344

    private readonly FlyingMissX[] _items = new FlyingMissX[Capacity];
    private int _cursor;
    private uint _rngState = 0x9E3779B9u;

    public int ActiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Capacity; i++)
            {
                if (_items[i].Active)
                    count++;
            }
            return count;
        }
    }

    public ReadOnlySpan<FlyingMissX> Items => _items;

    public void Clear()
    {
        Array.Clear(_items);
        _cursor = 0;
    }

    /// <summary>
    /// Spawns a flying red "X" at <paramref name="screenPos"/>.
    /// </summary>
    /// <param name="screenPos">Spawn position in screen coordinates (note center or cursor).</param>
    /// <param name="sizeScale">Playfield-relative scale multiplier (e.g. 1.0 at 1080p; ~0.72 for subtle off-beat cursor clicks).</param>
    public void Spawn(Vector2 screenPos, float sizeScale = 1.0f)
    {
        if (!float.IsFinite(screenPos.X) || !float.IsFinite(screenPos.Y))
            return;

        float safeScale = float.IsFinite(sizeScale) ? Math.Clamp(sizeScale, 0.45f, 2.0f) : 1.0f;

        // Deterministic fast PRNG for lightweight zero-alloc organic spread
        float rHoriz = NextSigned01();            // [-1, +1]
        float rUp = Next01();                     // [0, 1]
        float rDur = Next01();                    // [0, 1]
        float rRot = NextSigned01();              // [-1, +1]

        float vx = rHoriz * 115f * safeScale;
        float vy = -(115f + rUp * 85f) * safeScale;
        float startAngleDeg = rRot * 14f;
        // Spin naturally in the direction of horizontal travel
        float angularVelDeg = (vx >= 0f ? 1f : -1f) * (58f + MathF.Abs(rHoriz) * 82f);
        float duration = MinDurationSec + rDur * (MaxDurationSec - MinDurationSec);

        _items[_cursor] = new FlyingMissX
        {
            ScreenPos = screenPos,
            Velocity = new Vector2(vx, vy),
            Gravity = BaseGravityPxPerSec2 * safeScale,
            RotationDeg = startAngleDeg,
            AngularVelocityDeg = angularVelDeg,
            BaseHalfSizePx = 5.5f * safeScale,
            AgeSec = 0f,
            DurationSec = duration,
            Active = true
        };

        _cursor = (_cursor + 1) % Capacity;
    }

    /// <summary>
    /// Advances projectile physics (velocity + gravity arc + angular spin) and recycles expired instances.
    /// </summary>
    public void Update(float dtSec)
    {
        if (!float.IsFinite(dtSec) || dtSec <= 0f)
            return;

        float dt = MathF.Min(dtSec, 0.05f);
        for (int i = 0; i < Capacity; i++)
        {
            ref FlyingMissX item = ref _items[i];
            if (!item.Active)
                continue;

            item.AgeSec += dt;
            if (item.AgeSec >= item.DurationSec)
            {
                item.Active = false;
                continue;
            }

            // Symplectic Euler integration for smooth parabolic gravity arc
            item.Velocity.Y += item.Gravity * dt;
            item.ScreenPos += item.Velocity * dt;
            item.Velocity.X *= MathF.Exp(-dt * 1.45f);
            item.RotationDeg += item.AngularVelocityDeg * dt;
        }
    }

    /// <summary>
    /// Computes the current pop scale (1.25x settling smoothly to 1.0x via OutQuint).
    /// </summary>
    public static float EvaluateScale(float ageSec, float durationSec)
    {
        if (durationSec <= 1e-4f)
            return SettledScale;

        float t = Math.Clamp(ageSec / durationSec, 0f, 1f);
        float settle = UiMotion.OutQuint(MathF.Min(1f, t * 4.2f));
        return InitialPopScale - (InitialPopScale - SettledScale) * settle;
    }

    /// <summary>
    /// Computes the current alpha (1.0 fading smoothly to 0.0 over the particle lifetime).
    /// </summary>
    public static float EvaluateAlpha(float ageSec, float durationSec)
    {
        if (durationSec <= 1e-4f)
            return 0f;

        float t = Math.Clamp(ageSec / durationSec, 0f, 1f);
        return Math.Clamp(1f - t * t, 0f, 1f);
    }

    /// <summary>
    /// Renders all active flying red "X" particles with crisp rotated arms, rounded caps, and subtle glow.
    /// </summary>
    public void Render(bool isLightMode = false)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref readonly FlyingMissX item = ref _items[i];
            if (!item.Active)
                continue;

            float alpha = EvaluateAlpha(item.AgeSec, item.DurationSec);
            if (alpha <= 0.005f)
                continue;

            float scale = EvaluateScale(item.AgeSec, item.DurationSec);
            float armHalf = item.BaseHalfSizePx * scale;
            float stroke = MathF.Max(1.6f, armHalf * 0.30f);

            float rad = item.RotationDeg * (MathF.PI / 180f);
            float cos = MathF.Cos(rad);
            float sin = MathF.Sin(rad);

            // Two orthogonal diagonals rotated by RotationDeg
            Vector2 d1 = new((cos - sin) * 0.70710678f * armHalf, (sin + cos) * 0.70710678f * armHalf);
            Vector2 d2 = new((cos + sin) * 0.70710678f * armHalf, (sin - cos) * 0.70710678f * armHalf);

            Vector2 a0 = item.ScreenPos - d1;
            Vector2 a1 = item.ScreenPos + d1;
            Vector2 b0 = item.ScreenPos - d2;
            Vector2 b1 = item.ScreenPos + d2;

            // Soft crimson outer halo for high visibility against dark/vibrant backgrounds
            if (!isLightMode)
            {
                Color glow = new(VibrantRed.R, VibrantRed.G, VibrantRed.B, (byte)(85 * alpha));
                DrawCrossStrokes(a0, a1, b0, b1, stroke * 1.95f, glow);
            }

            // Crisp dark backing rim for sharp contrast on any cover art
            Color rim = new((byte)20, (byte)4, (byte)8, (byte)((isLightMode ? 80 : 185) * alpha));
            DrawCrossStrokes(a0, a1, b0, b1, stroke * 1.28f, rim);

            // Primary osu! miss red (#ED1121)
            Color core = new(CoreRed.R, CoreRed.G, CoreRed.B, (byte)(255 * alpha));
            DrawCrossStrokes(a0, a1, b0, b1, stroke, core);

            // Vibrant inner highlight (#FF3344)
            Color inner = new(VibrantRed.R, VibrantRed.G, VibrantRed.B, (byte)(235 * alpha));
            DrawCrossStrokes(a0, a1, b0, b1, stroke * 0.48f, inner);
        }
    }

    private static void DrawCrossStrokes(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1, float thickness, Color color)
    {
        float capR = thickness * 0.5f;
        Raylib.DrawLineEx(a0, a1, thickness, color);
        Raylib.DrawLineEx(b0, b1, thickness, color);
        Raylib.DrawCircleV(a0, capR, color);
        Raylib.DrawCircleV(a1, capR, color);
        Raylib.DrawCircleV(b0, capR, color);
        Raylib.DrawCircleV(b1, capR, color);
    }

    private float Next01()
    {
        // Xorshift32
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x;
        return (x & 0x00FFFFFFu) / 16777215f;
    }

    private float NextSigned01() => Next01() * 2f - 1f;

    public struct FlyingMissX
    {
        public Vector2 ScreenPos;
        public Vector2 Velocity;
        public float Gravity;
        public float RotationDeg;
        public float AngularVelocityDeg;
        public float BaseHalfSizePx;
        public float AgeSec;
        public float DurationSec;
        public bool Active;
    }
}
