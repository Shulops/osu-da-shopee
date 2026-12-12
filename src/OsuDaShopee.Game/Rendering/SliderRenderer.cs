using System.Numerics;
using System.Runtime.CompilerServices;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Math;
using OsuDaShopee.Core.Settings;
using Raylib_cs;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Renders self-intersecting osu! sliders without overlap alpha seams by caching each active slider
/// into a depth-buffered offscreen <see cref="RenderTexture2D"/> using <see cref="ShaderLibrary.SliderDepthShader"/>.
/// </summary>
public sealed class SliderRenderer : IDisposable
{
    private const int MaxCachedSliders = 16;
    private const int EndpointCapSegments = 28;
    private const int JointCapSegments = 18;
    private const float SliderBodyAlpha = 0.76f;
    private const float SliderBorderStart = 0.85f;

    private readonly ShaderLibrary _shaders;
    private readonly Dictionary<SliderCacheKey, LinkedListNode<CachedSliderEntry>> _cache = new();
    private readonly LinkedList<CachedSliderEntry> _lru = new();
    private readonly List<Vector2> _screenPointsScratch = new(256);
    private bool _disposed;

    public SliderRenderer(ShaderLibrary shaders)
    {
        ArgumentNullException.ThrowIfNull(shaders);
        _shaders = shaders;
    }

    public int CachedCount => _cache.Count;

    public void InvalidateAll()
    {
        LinkedListNode<CachedSliderEntry>? node = _lru.First;
        while (node is not null)
        {
            if (Raylib.IsRenderTextureValid(node.Value.RenderTarget))
                Raylib.UnloadRenderTexture(node.Value.RenderTarget);
            node = node.Next;
        }

        _lru.Clear();
        _cache.Clear();
    }

    public void DrawSlider(
        Slider slider,
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        UiTheme theme,
        float fadeAlpha,
        Color? borderOverride = null,
        float snakeProgress01 = 1f)
    {
        ArgumentNullException.ThrowIfNull(slider);
        int id = RuntimeHelpers.GetHashCode(slider);
        DrawSliderInternal(
            id,
            slider,
            curve,
            tf,
            radiusOsu,
            bodyColor,
            borderOverride,
            theme,
            fadeAlpha,
            Raylib.GetScreenWidth(),
            Raylib.GetScreenHeight(),
            snakeProgress01);
    }

    public void DrawSlider(
        int sliderIndex,
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        UiTheme theme,
        float fadeAlpha)
    {
        DrawSliderInternal(
            sliderIndex,
            null,
            curve,
            tf,
            radiusOsu,
            bodyColor,
            null,
            theme,
            fadeAlpha,
            Raylib.GetScreenWidth(),
            Raylib.GetScreenHeight());
    }

    public void DrawSlider(
        int sliderIndex,
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        UiTheme theme,
        float fadeAlpha,
        int screenW,
        int screenH)
    {
        DrawSliderInternal(sliderIndex, null, curve, tf, radiusOsu, bodyColor, null, theme, fadeAlpha, screenW, screenH);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        InvalidateAll();
    }

    private void DrawSliderInternal(
        int sliderId,
        Slider? sliderObj,
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        Color? borderOverride,
        UiTheme theme,
        float fadeAlpha,
        int screenW,
        int screenH,
        float snakeProgress01 = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(tf);
        ArgumentNullException.ThrowIfNull(theme);

        float clampedAlpha = Math.Clamp(fadeAlpha, 0f, 1f);
        if (clampedAlpha <= 0.001f || curve.SampledPoints.Count == 0)
            return;

        int safeW = Math.Max(1, screenW);
        int safeH = Math.Max(1, screenH);
        uint colorKey = ((uint)bodyColor.R << 24) | ((uint)bodyColor.G << 16) | ((uint)bodyColor.B << 8) | bodyColor.A;
        Color resolvedBorder = borderOverride ?? (theme.IsLightMode ? new Color(248, 250, 252, 255) : Color.White);
        uint borderKey = ((uint)resolvedBorder.R << 24) | ((uint)resolvedBorder.G << 16) | ((uint)resolvedBorder.B << 8) | resolvedBorder.A;
        var key = new SliderCacheKey(sliderId, theme.Id, safeW, safeH, colorKey, borderKey);

        CachedSliderEntry? entry = null;
        if (_cache.TryGetValue(key, out LinkedListNode<CachedSliderEntry>? node))
        {
            if (sliderObj is null || ReferenceEquals(node.Value.SliderObject, sliderObj))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                entry = node.Value;
            }
            else
            {
                EvictNode(node);
            }
        }

        if (entry is null)
        {
            entry = BuildSliderCacheEntry(key, sliderObj, curve, tf, radiusOsu, bodyColor, resolvedBorder, theme, safeW, safeH);
            if (entry is null)
                return;

            while (_cache.Count >= MaxCachedSliders && _lru.Last is not null)
                EvictNode(_lru.Last);

            var newNode = new LinkedListNode<CachedSliderEntry>(entry);
            _lru.AddFirst(newNode);
            _cache[key] = newNode;
        }

        if (snakeProgress01 < 0.995f)
        {
            DrawSnakingSlider(curve, tf, radiusOsu, bodyColor, borderOverride, theme, clampedAlpha, snakeProgress01);
            return;
        }

        byte tintAlpha = (byte)Math.Clamp((int)MathF.Round(clampedAlpha * 255f), 0, 255);
        Rectangle src = new(0f, 0f, entry.Width, -entry.Height);
        Rectangle dst = new(entry.OriginX, entry.OriginY, entry.Width, entry.Height);
        Raylib.DrawTexturePro(
            entry.RenderTarget.Texture,
            src,
            dst,
            Vector2.Zero,
            0f,
            new Color((byte)255, (byte)255, (byte)255, tintAlpha));
    }

    private CachedSliderEntry? BuildSliderCacheEntry(
        SliderCacheKey key,
        Slider? sliderObj,
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        Color borderColor,
        UiTheme theme,
        int screenW,
        int screenH)
    {
        _screenPointsScratch.Clear();
        IReadOnlyList<Vector2> sampled = curve.SampledPoints;
        float screenRadius = MathF.Max(2f, tf.ScaleLength(radiusOsu));

        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;

        for (int i = 0; i < sampled.Count; i++)
        {
            Vector2 s = tf.PlayfieldToScreen(sampled[i]);
            if (!float.IsFinite(s.X) || !float.IsFinite(s.Y))
                continue;

            if (_screenPointsScratch.Count == 0 || Vector2.DistanceSquared(_screenPointsScratch[^1], s) > 0.25f)
            {
                _screenPointsScratch.Add(s);
                if (s.X < minX) minX = s.X;
                if (s.Y < minY) minY = s.Y;
                if (s.X > maxX) maxX = s.X;
                if (s.Y > maxY) maxY = s.Y;
            }
        }

        if (_screenPointsScratch.Count == 0)
            return null;

        // Ensure the exact tail endpoint is preserved even if within 0.5px of previous sample
        Vector2 lastScreen = tf.PlayfieldToScreen(sampled[^1]);
        if (float.IsFinite(lastScreen.X) && float.IsFinite(lastScreen.Y) &&
            Vector2.DistanceSquared(_screenPointsScratch[^1], lastScreen) > 1e-4f)
        {
            _screenPointsScratch.Add(lastScreen);
            if (lastScreen.X < minX) minX = lastScreen.X;
            if (lastScreen.Y < minY) minY = lastScreen.Y;
            if (lastScreen.X > maxX) maxX = lastScreen.X;
            if (lastScreen.Y > maxY) maxY = lastScreen.Y;
        }

        float pad = screenRadius + 4f;
        if (!ComputeViewportClampedBounds(
                minX,
                minY,
                maxX,
                maxY,
                pad,
                screenW,
                screenH,
                out int originX,
                out int originY,
                out int boxW,
                out int boxH))
        {
            return null;
        }

        RenderTexture2D rt = Raylib.LoadRenderTexture(boxW, boxH);
        if (!Raylib.IsRenderTextureValid(rt))
            return null;

        Raylib.SetTextureFilter(rt.Texture, TextureFilter.Point);
        Raylib.SetTextureWrap(rt.Texture, TextureWrap.Clamp);

        _shaders.SetSliderDepthUniforms(borderColor, SliderBorderStart, SliderBodyAlpha, theme.IsGlossyAero);

        Raylib.BeginTextureMode(rt);
        Rlgl.DrawRenderBatchActive();
        Rlgl.ClearColor(0, 0, 0, 0);
        Rlgl.ClearScreenBuffers();
        Rlgl.EnableDepthTest();
        Rlgl.EnableDepthMask();
        Rlgl.DisableColorBlend();
        Rlgl.DisableBackfaceCulling();

        Raylib.BeginShaderMode(_shaders.SliderDepthShader);
        Rlgl.SetTexture(0);

        Vector2 origin = new(originX, originY);
        int ptCount = _screenPointsScratch.Count;

        Rlgl.Begin((int)DrawMode.Triangles);
        Rlgl.Color4ub(bodyColor.R, bodyColor.G, bodyColor.B, (byte)255);

        for (int i = 0; i < ptCount - 1; i++)
        {
            Vector2 a = _screenPointsScratch[i] - origin;
            Vector2 b = _screenPointsScratch[i + 1] - origin;
            Vector2 delta = b - a;
            float len = delta.Length();
            if (len < 1e-4f)
                continue;

            Vector2 dir = delta / len;
            Vector2 normal = new(-dir.Y, dir.X);
            Vector2 offset = normal * screenRadius;

            Vector2 aL = a - offset;
            Vector2 aR = a + offset;
            Vector2 bR = b + offset;
            Vector2 bL = b - offset;

            // Two front-facing triangles (screen-space negative cross product -> CCW in OpenGL NDC)
            EmitVertex(aL, -1f, 0f);
            EmitVertex(aR, 1f, 0f);
            EmitVertex(bR, 1f, 0f);

            EmitVertex(aL, -1f, 0f);
            EmitVertex(bR, 1f, 0f);
            EmitVertex(bL, -1f, 0f);

            if ((i & 7) == 7)
                Rlgl.CheckRenderBatchLimit(256);
        }

        for (int i = 0; i < ptCount; i++)
        {
            Vector2 center = _screenPointsScratch[i] - origin;
            int segments = (i == 0 || i == ptCount - 1) ? EndpointCapSegments : JointCapSegments;
            Rlgl.CheckRenderBatchLimit(segments * 3);
            EmitCapFan(center, screenRadius, segments);
        }

        Rlgl.End();
        Rlgl.DrawRenderBatchActive();
        Raylib.EndShaderMode();

        Rlgl.EnableBackfaceCulling();
        Rlgl.EnableColorBlend();
        Rlgl.DisableDepthTest();
        Raylib.EndTextureMode();

        return new CachedSliderEntry(key, sliderObj, rt, originX, originY, boxW, boxH);
    }

    internal static bool ComputeViewportClampedBounds(
        float minX,
        float minY,
        float maxX,
        float maxY,
        float pad,
        int screenW,
        int screenH,
        out int originX,
        out int originY,
        out int boxW,
        out int boxH)
    {
        originX = 0;
        originY = 0;
        boxW = 0;
        boxH = 0;

        if (screenW <= 0 || screenH <= 0 ||
            !float.IsFinite(minX) || !float.IsFinite(minY) ||
            !float.IsFinite(maxX) || !float.IsFinite(maxY) || !float.IsFinite(pad))
        {
            return false;
        }

        float rawMinX = minX - pad;
        float rawMinY = minY - pad;
        float rawMaxX = maxX + pad;
        float rawMaxY = maxY + pad;

        if (rawMaxX <= 0f || rawMaxY <= 0f || rawMinX >= screenW || rawMinY >= screenH)
            return false;

        originX = Math.Clamp((int)MathF.Floor(rawMinX), 0, screenW);
        originY = Math.Clamp((int)MathF.Floor(rawMinY), 0, screenH);
        int rightX = Math.Clamp((int)MathF.Ceiling(rawMaxX), 0, screenW);
        int bottomY = Math.Clamp((int)MathF.Ceiling(rawMaxY), 0, screenH);

        boxW = Math.Max(4, rightX - originX);
        boxH = Math.Max(4, bottomY - originY);

        if (originX + boxW > screenW)
            originX = Math.Max(0, screenW - boxW);
        if (originY + boxH > screenH)
            originY = Math.Max(0, screenH - boxH);

        return true;
    }

    private void DrawSnakingSlider(
        SliderCurve curve,
        PlayfieldTransform tf,
        float radiusOsu,
        Color bodyColor,
        Color? borderOverride,
        UiTheme theme,
        float fadeAlpha,
        float snakeProgress01)
    {
        float clampedAlpha = Math.Clamp(fadeAlpha, 0f, 1f);
        float clampedSnake = Math.Clamp(snakeProgress01, 0.02f, 1f);
        if (clampedAlpha <= 0.004f || curve.SampledPoints.Count == 0)
            return;

        IReadOnlyList<Vector2> sampled = curve.SampledPoints;
        float screenRadius = MathF.Max(2f, tf.ScaleLength(radiusOsu));
        float innerRadius = screenRadius * SliderBorderStart;
        Color borderCol = UiTheme.WithAlpha(borderOverride ?? (theme.IsLightMode ? new Color(248, 250, 252, 255) : Color.White), clampedAlpha * 0.90f);
        Color innerCol = UiTheme.WithAlpha(bodyColor, clampedAlpha * SliderBodyAlpha);

        int maxIdx = Math.Clamp((int)MathF.Ceiling((sampled.Count - 1) * clampedSnake), 1, sampled.Count - 1);
        int step = Math.Max(1, maxIdx / 28);

        // Pass 1: outer border
        Vector2 prev = tf.PlayfieldToScreen(sampled[0]);
        Raylib.DrawCircleV(prev, screenRadius, borderCol);
        for (int i = step; i <= maxIdx; i += step)
        {
            Vector2 cur = tf.PlayfieldToScreen(sampled[i]);
            Raylib.DrawLineEx(prev, cur, screenRadius * 2f, borderCol);
            Raylib.DrawCircleV(cur, screenRadius, borderCol);
            prev = cur;
        }
        Vector2 tip = tf.PlayfieldToScreen(curve.PositionAtProgress(clampedSnake));
        Raylib.DrawLineEx(prev, tip, screenRadius * 2f, borderCol);
        Raylib.DrawCircleV(tip, screenRadius, borderCol);

        // Pass 2: inner body
        prev = tf.PlayfieldToScreen(sampled[0]);
        Raylib.DrawCircleV(prev, innerRadius, innerCol);
        for (int i = step; i <= maxIdx; i += step)
        {
            Vector2 cur = tf.PlayfieldToScreen(sampled[i]);
            Raylib.DrawLineEx(prev, cur, innerRadius * 2f, innerCol);
            Raylib.DrawCircleV(cur, innerRadius, innerCol);
            prev = cur;
        }
        Raylib.DrawLineEx(prev, tip, innerRadius * 2f, innerCol);
        Raylib.DrawCircleV(tip, innerRadius, innerCol);
    }

    private void EvictNode(LinkedListNode<CachedSliderEntry> node)
    {
        _lru.Remove(node);
        _cache.Remove(node.Value.Key);
        if (Raylib.IsRenderTextureValid(node.Value.RenderTarget))
            Raylib.UnloadRenderTexture(node.Value.RenderTarget);
    }

    private static void EmitCapFan(Vector2 center, float radius, int segments)
    {
        float step = MathF.Tau / segments;
        for (int s = 0; s < segments; s++)
        {
            // Decreasing angle order produces negative screen-space cross product (CCW in OpenGL NDC)
            float a0 = -(s * step);
            float a1 = -((s + 1) * step);
            float c0 = MathF.Cos(a0);
            float s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1);
            float s1 = MathF.Sin(a1);

            EmitVertex(center, 0f, 0f);
            EmitVertex(new Vector2(center.X + c0 * radius, center.Y + s0 * radius), c0, s0);
            EmitVertex(new Vector2(center.X + c1 * radius, center.Y + s1 * radius), c1, s1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EmitVertex(Vector2 pos, float u, float v)
    {
        Rlgl.TexCoord2f(u, v);
        Rlgl.Vertex2f(pos.X, pos.Y);
    }

    private readonly record struct SliderCacheKey(
        int SliderId,
        VisualThemeId ThemeId,
        int ScreenW,
        int ScreenH,
        uint BodyColorRgba,
        uint BorderColorRgba);

    private sealed class CachedSliderEntry(
        SliderCacheKey key,
        Slider? sliderObject,
        RenderTexture2D renderTarget,
        int originX,
        int originY,
        int width,
        int height)
    {
        public SliderCacheKey Key { get; } = key;
        public Slider? SliderObject { get; } = sliderObject;
        public RenderTexture2D RenderTarget { get; } = renderTarget;
        public int OriginX { get; } = originX;
        public int OriginY { get; } = originY;
        public int Width { get; } = width;
        public int Height { get; } = height;
    }
}
